using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Extensions;

/// <summary>Optional <c>rwml-pack.properties</c> manifest inside an extension pack.</summary>
public sealed class ExtensionPackManifest
{
    public const string Entry = "rwml-pack.properties";
    public const string AlternateEntry = "META-INF/" + Entry;

    public static ExtensionPackManifest Empty { get; } = new(string.Empty, string.Empty,
        Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
        new Dictionary<string, string>(StringComparer.Ordinal));

    public ExtensionPackManifest(string name, string version, IReadOnlyList<string> authors,
        IReadOnlyList<string> enabled, IReadOnlyList<string> disabled,
        IReadOnlyDictionary<string, string> pins)
    {
        Name = name ?? string.Empty;
        Version = version ?? string.Empty;
        Authors = authors.ToArray();
        Enabled = enabled.ToArray();
        Disabled = disabled.ToArray();
        Pins = new Dictionary<string, string>(pins, StringComparer.Ordinal);
    }

    public string Name { get; }

    public string Version { get; }

    public IReadOnlyList<string> Authors { get; }

    public IReadOnlyList<string> Enabled { get; }

    public IReadOnlyList<string> Disabled { get; }

    public IReadOnlyDictionary<string, string> Pins { get; }

    internal static ExtensionPackManifest Read(System.IO.Compression.ZipArchive zip)
    {
        var entry = zip.GetEntry(Entry) ?? zip.GetEntry(AlternateEntry);
        if (entry is null)
        {
            return Empty;
        }

        using var stream = entry.Open();
        var properties = JavaProperties.Load(stream, System.Text.Encoding.UTF8);
        var pins = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in properties.Names)
        {
            if (!key.StartsWith("pin.", StringComparison.Ordinal))
            {
                continue;
            }

            var id = key["pin.".Length..].Trim();
            var version = properties.Get(key, string.Empty).Trim();
            if (id.Length > 0 && version.Length > 0)
            {
                pins[id] = version;
            }
        }

        var authors = new List<string>(Values(properties.Get("authors")));
        foreach (var single in Values(properties.Get("author")))
        {
            if (!authors.Contains(single))
            {
                authors.Add(single);
            }
        }

        return new ExtensionPackManifest(
            Value(properties.Get("name")),
            Value(properties.Get("version")),
            authors,
            Values(properties.Get("enabled")),
            Values(properties.Get("disabled")),
            pins);
    }

    private static string Value(string? raw) => raw?.Trim() ?? string.Empty;

    private static List<string> Values(string? raw)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        foreach (var part in raw.Split(new[] { ',', ';', ' ', '\t', '\r', '\n', '\f' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim();
            if (trimmed.Length > 0 && !result.Contains(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }
}
