namespace Rwml.Win.Core.Extensions;

/// <summary>
/// Immutable management data for one archive, including archives that cannot be read.
/// Mirrors RWML's <c>ExtensionEntry</c> so the launcher can show exactly what the game will load.
/// </summary>
public sealed class ExtensionEntry
{
    public ExtensionEntry(string? id, string name, string version, string description,
        IReadOnlyList<string> authors, IReadOnlyList<string> dependencies, string? source,
        bool builtIn, bool enabled, bool loaded, string problem,
        bool versionSelected = true, bool versionChoiceRequired = false)
    {
        Id = id;
        Name = name;
        Version = version;
        Description = description;
        Authors = authors.ToArray();
        Dependencies = dependencies.ToArray();
        Source = source;
        BuiltIn = builtIn;
        Enabled = enabled;
        Loaded = loaded;
        Problem = problem;
        VersionSelected = versionSelected;
        VersionChoiceRequired = versionChoiceRequired;
    }

    public string? Id { get; }

    public string Name { get; }

    public string Version { get; }

    public string Description { get; }

    public IReadOnlyList<string> Authors { get; }

    public IReadOnlyList<string> Dependencies { get; }

    public string? Source { get; }

    public bool BuiltIn { get; }

    public bool Enabled { get; }

    public bool Loaded { get; }

    public string Problem { get; }

    public bool VersionSelected { get; }

    public bool VersionChoiceRequired { get; }

    public bool Valid => Id is not null;

    public string FileName => Source is null ? string.Empty : Path.GetFileName(Source);

    public override string ToString() => $"{Id ?? FileName} {Version}";
}
