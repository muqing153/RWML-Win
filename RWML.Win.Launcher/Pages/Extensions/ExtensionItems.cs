using Rwml.Win.Launcher.Localization;
using System.ComponentModel;
using System.Windows;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Repository;
using Rwml.Win.Core.Versions;
using Rwml.Win.Launcher.Services;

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

    internal ExtensionItem(ExtensionEntry entry, int archiveCount, bool global, bool reference,
        ExtensionNote? note, DateTime? importedAt)
    {
        _global = global;
        _reference = reference;
        Entry = entry;
        ArchiveCount = archiveCount;
        Note = note;
        ImportedText = importedAt is DateTime time ? string.Format(Strings.ExtensionsImportedAt, time) : string.Empty;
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

    internal ExtensionNote? Note { get; }

    public string OriginalName => Entry.Valid ? _name : Entry.FileName;

    public string OriginalDescription => _description;

    public string Name => string.IsNullOrEmpty(Note?.Name) ? OriginalName : Note.Name;

    public string ImportedText { get; }

    public Visibility ImportedVisibility => ImportedText.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public string Version => Entry.Version;

    public string Id => Entry.Id ?? Entry.FileName;

    public string Description => string.IsNullOrEmpty(Note?.Description) ? OriginalDescription : Note.Description;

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
        bool supported, string? installVersion, bool hasUpdate)
    {
        Entry = entry;
        InstalledVersion = installedVersion;
        IsPreview = preview;
        Supported = supported;
        InstallVersion = installVersion ?? entry.Version;
        HasUpdate = hasUpdate;
        ActionText = GetActionText(installedVersion, hasUpdate);
        InstalledText = installedVersion is null
            ? Strings.ExtensionsNotInstalled
            : Strings.ExtensionsInstalledVersion + ": " + installedVersion;
        PreviewText = Strings.ExtensionsDownloadPreview.Replace("{0}", entry.Version);
        TagsText = string.Join(" · ", entry.Categories.Concat(entry.Platforms).Concat(entry.Tags).Distinct());
        DownloadsText = entry.Downloads > 0
            ? Strings.ExtensionsDownloads + ": " + entry.Downloads.ToString("N0")
            : string.Empty;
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

    public string NotesText { get; }

    public string InstallVersion { get; }

    public bool HasUpdate { get; }

    internal static string GetActionText(string? installedVersion, bool hasUpdate) =>
        hasUpdate ? Strings.ExtensionsUpdate
            : installedVersion is null ? Strings.ExtensionsInstall : Strings.ExtensionsReinstall;

    public bool CanInstall => Supported;

    public Visibility PreviewVisibility => IsPreview ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TagsVisibility => TagsText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DownloadsVisibility => DownloadsText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility NotesVisibility => NotesText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}
