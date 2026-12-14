// ============================================================
// 文件：RWML.Win.Core/Repository/RepositoryModels.cs
// 职责：定义仓储目录、条目、归档、分片与安装结果的不可变数据模型及少量派生查询。
// ============================================================

using System.Text.RegularExpressions;
using Rwml.Win.Core.Extensions;

namespace Rwml.Win.Core.Repository;

/// <summary>读取目录或安装归档失败时抛出的异常，异常消息面向最终用户展示。</summary>
public sealed class RepositoryException : IOException
{
    /// <summary>以用户可见的消息创建异常。</summary>
    public RepositoryException(string message) : base(message)
    {
    }

    /// <summary>以用户可见的消息和内部原因创建异常，便于保留原始调用链。</summary>
    public RepositoryException(string message, Exception? inner) : base(message, inner)
    {
    }
}

/// <summary>下载进度回调；可能从工作线程调用。</summary>
/// <param name="downloaded">累计已下载字节数。</param>
/// <param name="total">预计总字节数，可能为 0 表示未知。</param>
/// <param name="message">当前阶段的可读描述。</param>
public delegate void TransferProgress(long downloaded, long total, string message);

/// <summary>为 <see cref="TransferProgress"/> 提供常用回调实例。</summary>
public static class TransferProgressExtensions
{
    /// <summary>不做任何事的空回调，用于调用方不关心进度时占位。</summary>
    public static readonly TransferProgress Noop = (_, _, _) => { };
}

/// <summary>某个扩展在目录中发布的最新信息。</summary>
public sealed class CatalogEntry
{
    /// <summary>以目录字段创建条目，构造时对所有字符串字段做去空白并复制集合。</summary>
    /// <param name="id">扩展唯一标识。</param>
    /// <param name="name">展示名称，为空时回退为 <paramref name="id"/>。</param>
    /// <param name="version">该条目对应的版本号。</param>
    /// <param name="apiVersion">所需 API 版本。</param>
    /// <param name="summary">一句话简介。</param>
    /// <param name="description">详细描述。</param>
    /// <param name="authors">作者列表。</param>
    /// <param name="tags">标签列表。</param>
    /// <param name="categories">分类列表。</param>
    /// <param name="license">许可证标识。</param>
    /// <param name="homepage">主页地址。</param>
    /// <param name="iconUrl">图标地址。</param>
    /// <param name="platforms">支持的平台列表。</param>
    /// <param name="downloads">下载量。</param>
    /// <param name="updatedAt">最后更新时间文本。</param>
    /// <param name="notes">更新说明。</param>
    /// <param name="artifacts">可下载归档列表。</param>
    public CatalogEntry(string id, string name, string version, string apiVersion, string summary,
        string description, IEnumerable<string> authors, IEnumerable<string> tags,
        IEnumerable<string> categories, string license, string homepage, string iconUrl,
        IEnumerable<string> platforms, long downloads, string updatedAt, string notes,
        IEnumerable<ExtensionArtifact> artifacts)
    {
        Id = (id ?? string.Empty).Trim();
        Name = string.IsNullOrWhiteSpace(name) ? Id : name.Trim();
        Version = (version ?? string.Empty).Trim();
        ApiVersion = (apiVersion ?? string.Empty).Trim();
        Summary = (summary ?? string.Empty).Trim();
        Description = (description ?? string.Empty).Trim();
        Authors = Copy(authors);
        Tags = Copy(tags);
        Categories = Copy(categories);
        License = (license ?? string.Empty).Trim();
        Homepage = (homepage ?? string.Empty).Trim();
        IconUrl = (iconUrl ?? string.Empty).Trim();
        Platforms = Copy(platforms);
        Downloads = downloads;
        UpdatedAt = (updatedAt ?? string.Empty).Trim();
        Notes = (notes ?? string.Empty).Trim();
        Artifacts = artifacts.ToArray();
    }

    /// <summary>扩展的唯一标识。</summary>
    public string Id { get; }

    /// <summary>展示名称，目录未提供时等于 <see cref="Id"/>。</summary>
    public string Name { get; }

    /// <summary>该条目对应的版本号。</summary>
    public string Version { get; }

    /// <summary>条目声明所需的 API 版本。</summary>
    public string ApiVersion { get; }

    /// <summary>一句话简介。</summary>
    public string Summary { get; }

    /// <summary>详细描述。</summary>
    public string Description { get; }

    /// <summary>作者列表。</summary>
    public IReadOnlyList<string> Authors { get; }

    /// <summary>标签列表，参与关键词索引。</summary>
    public IReadOnlyList<string> Tags { get; }

    /// <summary>分类列表，参与关键词索引。</summary>
    public IReadOnlyList<string> Categories { get; }

    /// <summary>许可证标识。</summary>
    public string License { get; }

    /// <summary>主页地址。</summary>
    public string Homepage { get; }

    /// <summary>图标地址。</summary>
    public string IconUrl { get; }

    /// <summary>声明支持的平台列表；为空表示不限平台。</summary>
    public IReadOnlyList<string> Platforms { get; }

    /// <summary>目录统计的下载量。</summary>
    public long Downloads { get; }

    /// <summary>最后更新时间的原始文本。</summary>
    public string UpdatedAt { get; }

    /// <summary>更新说明文本。</summary>
    public string Notes { get; }

    /// <summary>该条目全部可下载归档。</summary>
    public IReadOnlyList<ExtensionArtifact> Artifacts { get; }

    public IReadOnlyList<ExtensionArtifact> ArtifactsFor(string platform) =>
        Artifacts.Where(artifact => artifact.Matches(platform)).ToArray();

    public bool Supports(string platform) =>
        Platforms.Count == 0 || Platforms.Any(value => value.Equals(platform, StringComparison.OrdinalIgnoreCase));

    public IReadOnlySet<string> Keywords()
    {
        var keywords = new HashSet<string>(StringComparer.Ordinal)
        {
            Id.ToLowerInvariant(),
            Name.ToLowerInvariant(),
        };
        foreach (var value in Tags)
        {
            keywords.Add(value.ToLowerInvariant());
        }

        foreach (var value in Categories)
        {
            keywords.Add(value.ToLowerInvariant());
        }

        foreach (var word in Regex.Split(Summary.ToLowerInvariant(), @"[^\p{L}\p{N}]+"))
        {
            if (word.Length > 0)
            {
                keywords.Add(word);
            }
        }

        return keywords;
    }

    private static IReadOnlyList<string> Copy(IEnumerable<string>? values) =>
        (values ?? Array.Empty<string>())
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value.Trim())
        .ToArray();

    public override string ToString() => $"CatalogEntry{{{Id} {Version}, {Artifacts.Count} artifact(s)}}";
}

/// <summary>One downloadable archive of a catalog entry.</summary>
public sealed class ExtensionArtifact
{
    public ExtensionArtifact(string id, string platform, string url, string sha256, long size,
        string version = "", IEnumerable<ExtensionPart>? parts = null)
    {
        if (size < 0)
        {
            throw new ArgumentException("Artifact size cannot be negative", nameof(size));
        }

        Id = (id ?? string.Empty).Trim();
        Platform = (platform ?? string.Empty).Trim();
        Url = (url ?? string.Empty).Trim();
        Sha256 = (sha256 ?? string.Empty).Trim().ToLowerInvariant();
        Size = size;
        Version = (version ?? string.Empty).Trim();
        Parts = (parts ?? Array.Empty<ExtensionPart>()).ToArray();
    }

    public string Id { get; }

    public string Platform { get; }

    public string Url { get; }

    public string Sha256 { get; }

    public long Size { get; }

    public string Version { get; }

    public IReadOnlyList<ExtensionPart> Parts { get; }

    public bool Matches(string target) =>
        Platform.Length == 0 || Platform.Equals(target, StringComparison.OrdinalIgnoreCase);

    public bool Usable() => Url.Length > 0 && Regex.IsMatch(Sha256, "^[0-9a-f]{64}$");
}

/// <summary>A reusable, versioned ZIP fragment of an extension.</summary>
public sealed class ExtensionPart
{
    public ExtensionPart(string name, string version, string target, string url, string sha256, long size)
    {
        Name = name ?? string.Empty;
        Version = version ?? string.Empty;
        Target = target ?? string.Empty;
        Url = url ?? string.Empty;
        Sha256 = sha256 ?? string.Empty;
        Size = size;
    }

    public string Name { get; }

    public string Version { get; }

    public string Target { get; }

    public string Url { get; }

    public string Sha256 { get; }

    public long Size { get; }

    public bool AppliesTo(string system) =>
        Target.Length == 0 || Target.Equals(system, StringComparison.OrdinalIgnoreCase);

    public bool Usable() =>
        Name.Length > 0 && Version.Length > 0 && Url.Length > 0
        && Regex.IsMatch(Sha256, "^[0-9a-fA-F]{64}$") && Size > 0;
}

/// <summary>A fetched repository catalog.</summary>
public sealed class Catalog
{
    public Catalog(string name, string source, string generatedAt,
        IEnumerable<CatalogEntry> entries, IEnumerable<CatalogEntry>? previews = null)
    {
        Name = (name ?? string.Empty).Trim();
        Source = (source ?? string.Empty).Trim();
        GeneratedAt = (generatedAt ?? string.Empty).Trim();
        Entries = entries.ToArray();
        Previews = (previews ?? Array.Empty<CatalogEntry>()).ToArray();
    }

    public string Name { get; }

    public string Source { get; }

    public string GeneratedAt { get; }

    public IReadOnlyList<CatalogEntry> Entries { get; }

    public IReadOnlyList<CatalogEntry> Previews { get; }

    public int Size => Entries.Count;

    public CatalogEntry? Find(string? id) => Find(Entries, id);

    public CatalogEntry? FindPreview(string? id) => Find(Previews, id);

    /// <summary>One entry per extension, including extensions that currently have only a preview.</summary>
    public IReadOnlyList<CatalogEntry> BrowseEntries()
    {
        var result = new List<CatalogEntry>(Entries);
        foreach (var preview in Previews)
        {
            if (Find(preview.Id) is null)
            {
                result.Add(preview);
            }
        }

        return result;
    }

    private static CatalogEntry? Find(IEnumerable<CatalogEntry> entries, string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return entries.FirstOrDefault(entry => entry.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>An installed extension that is behind the catalog.</summary>
public sealed record AvailableUpdate(string Id, string InstalledVersion, CatalogEntry Entry);

/// <summary>Outcome of installing one catalog entry.</summary>
public sealed class InstallReport
{
    public InstallReport(string id, string version, IEnumerable<ExtensionEntry> imported,
        IEnumerable<string> skipped, IDictionary<string, string> failed)
    {
        Id = (id ?? string.Empty).Trim();
        Version = (version ?? string.Empty).Trim();
        Imported = imported.ToArray();
        Skipped = skipped.ToArray();
        Failed = new Dictionary<string, string>(failed, StringComparer.Ordinal);
    }

    public string Id { get; }

    public string Version { get; }

    public IReadOnlyList<ExtensionEntry> Imported { get; }

    public IReadOnlyList<string> Skipped { get; }

    public IReadOnlyDictionary<string, string> Failed { get; }

    public bool RequiresRestart => Imported.Count > 0;

    public bool Complete => Failed.Count == 0;
}
