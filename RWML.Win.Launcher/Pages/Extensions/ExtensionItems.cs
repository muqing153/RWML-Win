using Rwml.Win.Launcher.Localization;
using System.ComponentModel;
using System.Windows;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Repository;
using Rwml.Win.Core.Versions;

namespace Rwml.Win.Launcher.Pages.Extensions;

/// <summary>
/// One installed archive row. Missing archives are represented with an empty ID.
/// The enabled flag and derived status are mutable and notify the UI, so toggling a row updates it
/// in place instead of rebuilding the list (which would discard the clicked checkbox while its
/// Click handler is still running).
/// </summary>
public sealed class ExtensionItem : INotifyPropertyChanged
{
    private readonly string _name;

    private readonly string _description;
    private readonly bool _global;
    private readonly bool _reference;


    private bool _enabled;

    private string _status;

    private string _problem;

    public ExtensionItem(ExtensionEntry entry, int archiveCount, bool global = false, bool reference = false)
    {
        _global = global;
        _reference = reference;
        Entry = entry;
        ArchiveCount = archiveCount;
        RemoveText = Strings.ExtensionsRemove;
        ChooseText = Strings.ExtensionsUseVersion;
        BuiltInText = Strings.ExtensionsBuiltin;
        _enabled = entry.Enabled;
        _status = StatusOf(entry, archiveCount, _enabled);
        _problem = entry.Problem;
        var isDefaultInterface = entry.Id == ExtensionLibrary.BuiltInId;
        _name = isDefaultInterface ? Strings.ExtensionsIoGithubRwmlBuiltinName : entry.Name;
        _description = isDefaultInterface ? Strings.ExtensionsIoGithubRwmlBuiltinDescription : entry.Description;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ExtensionEntry Entry { get; }

    public int ArchiveCount { get; }

    public string Name => Entry.Valid ? _name : Entry.FileName;

    public string Version => Entry.Version;

    public string Id => Entry.Id ?? Entry.FileName;

    public string Description => _description;

    public string Status => _status;

    public string ProblemText => _problem;

    public bool Enabled => _enabled;

    public bool ToggleEnabled => !_global && Entry.Valid;

    public Visibility ToggleVisibility => _global ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ProblemVisibility => (_global && Entry.Valid) || string.IsNullOrEmpty(_problem)
        ? Visibility.Collapsed
        : Visibility.Visible;

    /// <summary>Immediately reflects a just-persisted toggle without touching the row container.</summary>
    public void ApplyEnabled(bool enabled) => Apply(enabled, _problem);

    /// <summary>Re-reads the enabled flag, status text and problem from a fresh catalog snapshot.</summary>
    public void RefreshFrom(ExtensionEntry newer) => Apply(newer.Enabled, newer.Problem);

    private void Apply(bool enabled, string problem)
    {
        if (_enabled != enabled)
        {
            _enabled = enabled;
            OnPropertyChanged(nameof(Enabled));
        }

        var status = StatusOf(Entry, ArchiveCount, _enabled);
        if (!string.Equals(_status, status, StringComparison.Ordinal))
        {
            _status = status;
            OnPropertyChanged(nameof(Status));
        }

        if (!string.Equals(_problem, problem, StringComparison.Ordinal))
        {
            _problem = problem;
            OnPropertyChanged(nameof(ProblemText));
            OnPropertyChanged(nameof(ProblemVisibility));
        }
    }

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public bool CanRemove => !_reference && !Entry.BuiltIn && !string.IsNullOrEmpty(Entry.Source);

    public bool CanChooseVersion => !_global && Entry.Valid && ArchiveCount > 1;

    public string RemoveText { get; }

    public string ChooseText { get; }

    public string BuiltInText { get; }

    public Visibility BuiltInVisibility => Entry.BuiltIn ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RemoveVisibility => CanRemove ? Visibility.Visible : Visibility.Collapsed;

    public Visibility VersionVisibility => CanChooseVersion ? Visibility.Visible : Visibility.Collapsed;

    private static string StatusOf(ExtensionEntry entry, int archiveCount, bool enabled)
    {
        if (!entry.Valid)
        {
            return Strings.ExtensionsInvalid;
        }

        if (archiveCount > 1)
        {
            if (entry.VersionChoiceRequired)
            {
                return enabled
                    ? Strings.ExtensionsVersionPending
                    : Strings.ExtensionsVersionPendingDisabled;
            }

            if (entry.VersionSelected)
            {
                return enabled
                    ? Strings.ExtensionsVersionSelected
                    : Strings.ExtensionsVersionSelectedDisabled;
            }

            return enabled
                ? Strings.ExtensionsVersionInactive
                : Strings.ExtensionsVersionInactiveDisabled;
        }

        return enabled ? Strings.ExtensionsEnabled : Strings.ExtensionsDisabled;
    }
}

/// <summary>One row of the remote catalog.</summary>
public sealed class BrowseItem
{
    public BrowseItem(CatalogEntry entry, string? installedVersion, bool preview,
        bool supported)
    {
        Entry = entry;
        InstalledVersion = installedVersion;
        IsPreview = preview;
        Supported = supported;
        ActionText = installedVersion is null
            ? Strings.ExtensionsInstall
            : ExtensionVersion.Compare(entry.Version, installedVersion) > 0
                ? Strings.ExtensionsUpdate
                : Strings.ExtensionsReinstall;
        InstalledText = installedVersion is null
            ? Strings.ExtensionsNotInstalled
            : Strings.ExtensionsInstalledVersion + ": " + installedVersion;
        PreviewText = Strings.ExtensionsDownloadPreview.Replace("{0}", entry.Version);
        TagsText = entry.Tags.Count > 0 ? string.Join(" · ", entry.Tags) : string.Empty;
        DownloadsText = entry.Downloads > 0
            ? Strings.ExtensionsDownloads + ": " + entry.Downloads.ToString("N0")
            : string.Empty;
        HomepageText = Strings.ExtensionsHomepage;
        NotesText = entry.Notes;
        Summary = string.IsNullOrWhiteSpace(entry.Summary) ? entry.Description : entry.Summary;
    }

    public CatalogEntry Entry { get; }

    public string? InstalledVersion { get; }

    public bool IsPreview { get; }

    public bool Supported { get; }

    public string Name => Entry.Name;

    public string Id => Entry.Id;

    public string Version => Entry.Version;

    public string Summary { get; }

    public string TagsText { get; }

    public string DownloadsText { get; }

    public string InstalledText { get; }

    public string ActionText { get; }

    public string PreviewText { get; }

    public string HomepageText { get; }

    public string NotesText { get; }

    public string Homepage => Entry.Homepage;

    public bool CanInstall => Supported && (IsPreview || Entry.ArtifactsFor("jvm").Count > 0);

    public Visibility PreviewVisibility => IsPreview ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TagsVisibility => TagsText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DownloadsVisibility => DownloadsText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility HomepageVisibility => Homepage.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility NotesVisibility => NotesText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}
