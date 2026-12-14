using System.Text.RegularExpressions;
using Rwml.Win.Core.Extensions;

namespace Rwml.Win.Core.Repository;

/// <summary>Failure to read the catalog or install an archive; the message is user-facing.</summary>
public sealed class RepositoryException : IOException
{
    public RepositoryException(string message) : base(message)
    {
    }

    public RepositoryException(string message, Exception? inner) : base(message, inner)
    {
    }
}

/// <summary>Download progress callback; may be invoked from a worker thread.</summary>
public delegate void TransferProgress(long downloaded, long total, string message);

public static class TransferProgressExtensions
{
    public static readonly TransferProgress Noop = (_, _, _) => { };
}

/// <summary>Latest published information for one extension.</summary>
public sealed class CatalogEntry
{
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

    public string Id { get; }

    public string Name { get; }

    public string Version { get; }

    public string ApiVersion { get; }

    public string Summary { get; }

    public string Description { get; }

    public IReadOnlyList<string> Authors { get; }

    public IReadOnlyList<string> Tags { get; }

    public IReadOnlyList<string> Categories { get; }

    public string License { get; }

    public string Homepage { get; }

    public string IconUrl { get; }

    public IReadOnlyList<string> Platforms { get; }

    public long Downloads { get; }

    public string UpdatedAt { get; }

    public string Notes { get; }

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
