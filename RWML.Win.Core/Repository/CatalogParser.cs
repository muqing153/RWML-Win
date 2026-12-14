// ============================================================
// 文件：RWML.Win.Core/Repository/CatalogParser.cs
// 职责：把仓储返回的目录 JSON 解析为模型对象，兼容多种字段别名并把相对地址解析为绝对地址。
// ============================================================

using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Repository;

/// <summary>把目录 JSON 文档转换为 <see cref="Catalog"/> 模型。</summary>
public static class CatalogParser
{
    /// <summary>解析目录 JSON，构建包含正式条目与预览条目的目录对象。</summary>
    /// <param name="json">目录文档的 JSON 文本。</param>
    /// <param name="source">目录文档自身地址，用于把相对下载地址解析为绝对地址。</param>
    /// <returns>解析得到的 <see cref="Catalog"/>。</returns>
    /// <exception cref="RepositoryException">JSON 非法、根节点不是对象或解析过程中出错时抛出。</exception>
    public static Catalog Parse(string json, Uri? source)
    {
        object? root;
        try
        {
            root = Json.Parse(json);
        }
        catch (ArgumentException invalid)
        {
            throw new RepositoryException(
                "The extension repository returned invalid JSON: " + invalid.Message, invalid);
        }

        if (root is not Dictionary<string, object?>)
        {
            throw new RepositoryException("The extension repository document must be a JSON object");
        }

        var document = Json.Object(root);
        var raw = document.ContainsKey("extensions")
            ? Json.Array(document["extensions"])
            : Json.Array(document.GetValueOrDefault("entries"));

        var stable = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
        var previews = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
        ReadEntries(raw, source, stable, previews);
        ReadEntries(Json.Array(document.GetValueOrDefault("previews")), source, previews, previews);
        return new Catalog(
            Json.String(document.GetValueOrDefault("name"), "RWML extension repository"),
            source?.ToString() ?? string.Empty,
            Json.String(document.GetValueOrDefault("generatedAt"), string.Empty),
            stable.Values,
            previews.Values);
    }

    private static void ReadEntries(IEnumerable<object?> raw, Uri? source,
        IDictionary<string, CatalogEntry> channel, IDictionary<string, CatalogEntry> previews)
    {
        var position = 0;
        foreach (var element in raw)
        {
            var entry = Entry(Json.Object(element), source, position++);
            if (entry is null)
            {
                continue;
            }

            var entries = ExtensionVersion.Parse(entry.Version).IsPreview() ? previews : channel;
            if (!entries.TryGetValue(entry.Id, out var previous)
                || ExtensionVersion.Compare(entry.Version, previous.Version) > 0)
            {
                entries[entry.Id] = entry;
            }
        }
    }

    private static CatalogEntry? Entry(Dictionary<string, object?> value, Uri? source, int position)
    {
        var id = Json.String(value.GetValueOrDefault("id"), string.Empty).Trim();
        if (id.Length == 0)
        {
            return null;
        }

        var artifacts = new List<ExtensionArtifact>();
        foreach (var element in Json.Array(value.GetValueOrDefault("artifacts")))
        {
            var artifact = Artifact(Json.Object(element), source, id);
            if (artifact is not null)
            {
                artifacts.Add(artifact);
            }
        }

        var version = Json.String(value.GetValueOrDefault("version"), string.Empty).Trim();
        if (version.Length == 0 && artifacts.Count > 0)
        {
            version = VersionFromUrl(artifacts[0].Url);
        }

        if (version.Length == 0)
        {
            return null;
        }

        return new CatalogEntry(
            id,
            Json.String(value.GetValueOrDefault("name"), id),
            version,
            Json.String(value.GetValueOrDefault("apiVersion"), string.Empty),
            Json.String(value.GetValueOrDefault("summary"), string.Empty),
            Json.String(value.GetValueOrDefault("description"), string.Empty),
            Json.Strings(value.GetValueOrDefault("authors")),
            Json.Strings(value.GetValueOrDefault("tags")),
            Json.Strings(value.GetValueOrDefault("categories")),
            Json.String(value.GetValueOrDefault("license"), string.Empty),
            Json.String(value.GetValueOrDefault("homepage"), string.Empty),
            Json.String(value.GetValueOrDefault("icon"),
                Json.String(value.GetValueOrDefault("iconUrl"), string.Empty)),
            Json.Strings(value.GetValueOrDefault("platforms")),
            Json.Integer(value.GetValueOrDefault("downloads"), 0L),
            Json.String(value.GetValueOrDefault("updatedAt"), string.Empty),
            Json.String(value.GetValueOrDefault("notes"),
                Json.String(value.GetValueOrDefault("changelog"), string.Empty)),
            artifacts);
    }

    private static ExtensionArtifact? Artifact(Dictionary<string, object?> value, Uri? source, string entryId)
    {
        var url = Json.String(value.GetValueOrDefault("url"),
            Json.String(value.GetValueOrDefault("downloadUrl"), string.Empty)).Trim();
        if (url.Length == 0)
        {
            return null;
        }

        var sha256 = Json.String(value.GetValueOrDefault("sha256"),
            Json.String(value.GetValueOrDefault("digest"), string.Empty)).Trim();
        if (sha256.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            sha256 = sha256[7..];
        }

        var platform = Json.String(value.GetValueOrDefault("platform"), string.Empty).Trim();
        if (platform.Length == 0)
        {
            platform = Json.String(value.GetValueOrDefault("target"), string.Empty).Trim();
        }

        var parts = new List<ExtensionPart>();
        foreach (var element in Json.Array(value.GetValueOrDefault("parts")))
        {
            var part = Json.Object(element);
            parts.Add(new ExtensionPart(
                Json.String(part.GetValueOrDefault("name"), string.Empty),
                Json.String(part.GetValueOrDefault("version"), string.Empty),
                Json.String(part.GetValueOrDefault("target"), string.Empty),
                Resolve(source, Json.String(part.GetValueOrDefault("url"), string.Empty)),
                Json.String(part.GetValueOrDefault("sha256"), string.Empty),
                Json.Integer(part.GetValueOrDefault("size"), 0L)));
        }

        return new ExtensionArtifact(
            Json.String(value.GetValueOrDefault("id"), entryId),
            platform,
            Resolve(source, url),
            sha256,
            Json.Integer(value.GetValueOrDefault("size"), 0L),
            Json.String(value.GetValueOrDefault("version"), string.Empty),
            parts);
    }

    /// <summary>Relative addresses resolve against the catalog URI, so a document can move host.</summary>
    private static string Resolve(Uri? source, string url)
    {
        if (source is null || url.Length == 0)
        {
            return url;
        }

        try
        {
            return source.IsAbsoluteUri && Uri.TryCreate(source, url, out var resolved)
                ? resolved.ToString()
                : url;
        }
        catch (UriFormatException)
        {
            return url;
        }
    }

    private static string VersionFromUrl(string url)
    {
        var name = url[(url.LastIndexOf('/') + 1)..];
        var dash = name.LastIndexOf('-');
        return dash > 0 ? name[(dash + 1)..] : string.Empty;
    }
}
