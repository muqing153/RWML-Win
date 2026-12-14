using System.ComponentModel;
using System.Windows;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Repository;
using Rwml.Win.Core.Versions;

namespace Rwml.Win.Launcher.Services;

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

    private readonly UiText _text;

    private bool _enabled;

    private string _status;

    private string _problem;

    public ExtensionItem(ExtensionEntry entry, int archiveCount, UiText text)
    {
        Entry = entry;
        ArchiveCount = archiveCount;
        _text = text;
        RemoveText = text.M("extensions.remove");
        ChooseText = text.M("extensions.useVersion");
        BuiltInText = text.M("extensions.builtin");
        _enabled = entry.Enabled;
        _status = StatusOf(entry, archiveCount, text, _enabled);
        _problem = entry.Problem;
        if (entry.BuiltIn && entry.Id is not null
            && text.Messages.HasKey("extensions." + entry.Id + ".name"))
        {
            _name = text.M("extensions." + entry.Id + ".name");
            _description = text.M("extensions." + entry.Id + ".description");
        }
        else
        {
            _name = entry.Name;
            _description = entry.Description;
        }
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

    public bool ToggleEnabled => Entry.Valid;

    public Visibility ProblemVisibility => string.IsNullOrEmpty(_problem)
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

        var status = StatusOf(Entry, ArchiveCount, _text, _enabled);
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

    public bool CanRemove => !Entry.BuiltIn && !string.IsNullOrEmpty(Entry.Source);

    public bool CanChooseVersion => Entry.Valid && ArchiveCount > 1;

    public string RemoveText { get; }

    public string ChooseText { get; }

    public string BuiltInText { get; }

    public Visibility BuiltInVisibility => Entry.BuiltIn ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RemoveVisibility => CanRemove ? Visibility.Visible : Visibility.Collapsed;

    public Visibility VersionVisibility => CanChooseVersion ? Visibility.Visible : Visibility.Collapsed;

    private static string StatusOf(ExtensionEntry entry, int archiveCount, UiText text, bool enabled)
    {
        if (!entry.Valid)
        {
            return text.M("extensions.invalid");
        }

        if (archiveCount > 1)
        {
            if (entry.VersionChoiceRequired)
            {
                return text.M(enabled
                    ? "extensions.versionPending"
                    : "extensions.versionPendingDisabled");
            }

            if (entry.VersionSelected)
            {
                return text.M(enabled
                    ? "extensions.versionSelected"
                    : "extensions.versionSelectedDisabled");
            }

            return text.M(enabled
                ? "extensions.versionInactive"
                : "extensions.versionInactiveDisabled");
        }

        return text.M(enabled ? "extensions.enabled" : "extensions.disabled");
    }
}

/// <summary>One row of the remote catalog.</summary>
public sealed class BrowseItem
{
    public BrowseItem(CatalogEntry entry, string? installedVersion, bool preview, UiText text,
        bool supported)
    {
        Entry = entry;
        InstalledVersion = installedVersion;
        IsPreview = preview;
        Supported = supported;
        ActionText = installedVersion is null
            ? text.M("extensions.install")
            : ExtensionVersion.Compare(entry.Version, installedVersion) > 0
                ? text.M("extensions.update")
                : text.M("extensions.reinstall");
        InstalledText = installedVersion is null
            ? text.M("extensions.notInstalled")
            : text.M("extensions.installedVersion") + ": " + installedVersion;
        PreviewText = text.M("extensions.downloadPreview").Replace("{0}", entry.Version);
        TagsText = entry.Tags.Count > 0 ? string.Join(" · ", entry.Tags) : string.Empty;
        DownloadsText = entry.Downloads > 0
            ? text.M("extensions.downloads") + ": " + entry.Downloads.ToString("N0")
            : string.Empty;
        HomepageText = text.M("extensions.homepage");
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
