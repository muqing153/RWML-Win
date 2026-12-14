namespace Rwml.Win.Core.Extensions;

/// <summary>Result of importing one zip extension pack.</summary>
public sealed class ExtensionPackReport
{
    public ExtensionPackReport(string name, string version, IEnumerable<ExtensionEntry> imported,
        IEnumerable<string> skipped, IDictionary<string, string> failed)
    {
        Name = name ?? string.Empty;
        Version = version ?? string.Empty;
        Imported = imported.ToArray();
        Skipped = skipped.ToArray();
        Failed = new Dictionary<string, string>(failed, StringComparer.Ordinal);
    }

    public string Name { get; }

    public string Version { get; }

    public IReadOnlyList<ExtensionEntry> Imported { get; }

    public IReadOnlyList<string> Skipped { get; }

    public IReadOnlyDictionary<string, string> Failed { get; }

    public int Installed => Imported.Count;

    public bool RequiresRestart => Imported.Count > 0;
}
