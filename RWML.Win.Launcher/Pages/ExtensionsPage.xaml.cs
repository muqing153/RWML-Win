using Rwml.Win.Launcher.Localization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

using Microsoft.Win32;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Repository;
using Rwml.Win.Core.Versions;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages;

public partial class ExtensionsPage : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private readonly ExtensionLibrary _library;
    private readonly bool _global;
    private readonly bool _reference;
    internal event EventHandler? ArchivesChanged;
    private readonly ObservableCollection<ExtensionItem> _installed = new();
    private readonly ObservableCollection<BrowseItem> _browse = new();
    private readonly Dictionary<string, string> _installedVersions = new(StringComparer.Ordinal);
    private IReadOnlyList<VersionGroup> _versionGroups = Array.Empty<VersionGroup>();
    private Catalog? _catalog;
    private bool _busy;
    private bool _browseLoaded;
    private string _installedQuery = string.Empty;
    private string _browseQuery = string.Empty;
    private int _updates;
    private int _refreshRequested;
    private bool _refreshRunning;
    private InstalledSnapshot? _snapshot;

    public ExtensionsPage(LauncherSession session, MainWindow window, bool catalogPage = false,
        ExtensionLibrary? library = null, bool global = false, bool reference = false)
    {
        _session = session;
        _window = window;
        _library = library ?? session.Library;
        _global = global;
        _reference = reference;
        InitializeComponent();
        if (library is not null)
        {
            PageTitle.Visibility = Visibility.Collapsed;
            RootLayout.Margin = new Thickness(0);
            InstalledPanel.Margin = new Thickness(0);
            InstalledScroll.MaxHeight = 340;
        }

        if (global || reference)
        {
            OpenExtensionsButton.Visibility = Visibility.Collapsed;
            if (global) RefreshButton.Visibility = Visibility.Collapsed;
            if (reference) ImportButton.Visibility = Visibility.Collapsed;
        }
        InstalledList.ItemsSource = _installed;
        BrowseList.ItemsSource = _browse;
        if (catalogPage)
        {
            PageTitle.Text = Strings.ExtensionCatalog;
            InstalledPanel.Visibility = Visibility.Collapsed;
            BrowsePanel.Visibility = Visibility.Visible;
            Loaded += CatalogLoaded;
        }
        else if (library is null)
        {
            Loaded += (_, _) => RefreshInstalled();
        }

        if (library is null) RefreshInstalled();
    }

    internal void RefreshInstalled()
    {
        // Reading descriptors hashes whole archives (one JVM package here is ~95 MiB), so parsing
        // runs on a worker thread. Requests are coalesced: a newer request discards the older
        // snapshot instead of queueing one rebuild after another.
        _refreshRequested++;
        if (!_refreshRunning)
        {
            _ = DrainRefreshesAsync();
        }
    }

    private async Task DrainRefreshesAsync()
    {
        _refreshRunning = true;
        try
        {
            while (true)
            {
                var requested = _refreshRequested;
                InstalledSnapshot snapshot;
                try
                {
                    snapshot = await Task.Run(BuildSnapshot);
                }
                catch (Exception failure)
                {
                    _session.Log("Could not refresh extensions: " + failure.Message);
                    return;
                }

                if (requested != _refreshRequested)
                {
                    continue;
                }

                ApplySnapshot(snapshot);
                if (_refreshRequested == requested)
                {
                    return;
                }
            }
        }
        finally
        {
            _refreshRunning = false;
        }
    }

    private InstalledSnapshot BuildSnapshot()
    {
        IReadOnlyList<ExtensionEntry> entries;
        try
        {
            entries = _library.Entries();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _session.Log("Could not read extensions: " + failure.Message);
            entries = Array.Empty<ExtensionEntry>();
        }

        var archives = VersionGroup.Scan(_library.Directory);
        var counts = archives
            .Where(item => item.Id is not null)
            .GroupBy(item => item.Id!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return new InstalledSnapshot(entries, counts);
    }

    private void ApplySnapshot(InstalledSnapshot snapshot)
    {
        _snapshot = snapshot;
        RebuildInstalledVersions(snapshot.Entries);
        RenderInstalled();
        UpdateInstalledNotice();

        // The catalog may finish loading before the installed archives are parsed. Rebuild the
        // browse rows so installed versions, "reinstall" and "update" reflect the parsed state.
        if (_catalog is not null)
        {
            RebuildBrowse();
        }
    }

    private void RebuildInstalledVersions(IReadOnlyList<ExtensionEntry> entries)
    {
        _installedVersions.Clear();
        foreach (var entry in entries)
        {
            if (!entry.Valid || entry.BuiltIn || entry.Id is null || entry.Version.Length == 0)
            {
                continue;
            }

            if (!_installedVersions.TryGetValue(entry.Id, out var current)
                || ExtensionVersion.Compare(entry.Version, current) > 0)
            {
                _installedVersions[entry.Id] = entry.Version;
            }
        }
    }

    /// <summary>Filters the cached snapshot in memory, so typing in the search box is immediate.</summary>
    private void RenderInstalled()
    {
        if (_snapshot is null)
        {
            return;
        }

        _installed.Clear();
        foreach (var entry in _snapshot.Entries
                     .Where(entry => (!_global || entry.Source is not null) && MatchesInstalled(entry))
                     .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(entry => entry.Version, StringComparer.OrdinalIgnoreCase))
        {
            var count = entry.Id is not null && _snapshot.Counts.TryGetValue(entry.Id, out var value)
                ? value
                : 1;
            _installed.Add(new ExtensionItem(entry, count, _global, _reference));
        }

        InstalledEmptyText.Visibility = _installed.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private bool MatchesInstalled(ExtensionEntry entry)
    {
        if (_installedQuery.Length == 0)
        {
            return true;
        }

        return Contains(entry.Name, _installedQuery)
               || Contains(entry.Id, _installedQuery)
               || Contains(entry.Description, _installedQuery);
    }

    private void UpdateInstalledNotice()
    {
        // The page subtitle already says changes take effect on the next launch, so the separate
        // "restart RWML to apply changes" banner is redundant. Only a required version choice,
        // which offers an action, still shows a notice.
        if (!_global && _library.VersionSelectionRequired)
        {
            InstalledNotice.Visibility = Visibility.Visible;
            InstalledNoticeText.Text = Strings.ExtensionsChooseVersionRequired;
            ChooseVersionButton.Visibility = Visibility.Visible;
        }
        else
        {
            InstalledNotice.Visibility = Visibility.Collapsed;
            ChooseVersionButton.Visibility = Visibility.Collapsed;
        }
    }

    private void InstalledSearchChanged(object sender, TextChangedEventArgs e)
    {
        // Filtering the cached snapshot is cheap, so there is no debounce timer and no reparse:
        // every keystroke updates the list immediately.
        _installedQuery = InstalledSearch.Text.Trim();
        RenderInstalled();
    }

    private void ToggleClick(object sender, RoutedEventArgs e)
    {
        // Enabling or disabling an extension only persists a flag, so it stays available while
        // the repository catalog or an archive download is in progress.
        if (_global || sender is not CheckBox { Tag: ExtensionItem item } box || !item.Entry.Valid
            || item.Entry.Id is null)
        {
            return;
        }

        var enabled = box.IsChecked == true;
        if (enabled == item.Enabled)
        {
            return;
        }

        try
        {
            _library.SetEnabled(item.Entry.Id, enabled);
            _session.Log((enabled ? "Enabled " : "Disabled ") + item.Entry.Id);

            // Update the row in place instead of rebuilding the collection. RefreshInstalled()
            // clears the ItemsControl, which would destroy this very checkbox while its Click
            // handler still runs (UI Automation reported ElementNotEnabled and clicks could be
            // lost). SyncInstalled() then folds in cross-extension effects such as conflicts.
            item.ApplyEnabled(enabled);
            SyncInstalled();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The click already flipped the visual state; pull it back from the source because
            // nothing was persisted. UpdateTarget keeps the binding attached, unlike assigning
            // IsChecked directly (which would replace the binding with a local value).
            box.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
            ShowError(failure.Message);
        }

        UpdateInstalledNotice();
    }

    /// <summary>
    /// Re-reads the catalog after a toggle and updates the already materialized rows in place,
    /// preserving the clicked checkbox, keyboard focus and the scroll offset.
    /// </summary>
    private void SyncInstalled()
    {
        IReadOnlyList<ExtensionEntry> entries;
        try
        {
            entries = _library.Entries();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _session.Log("Could not refresh extensions: " + failure.Message);
            return;
        }

        if (_snapshot is not null)
        {
            _snapshot = new InstalledSnapshot(entries, _snapshot.Counts);
        }

        var bySource = entries
            .Where(entry => entry.Source is not null)
            .GroupBy(entry => entry.Source!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var item in _installed)
        {
            if (item.Entry.Source is not null
                && bySource.TryGetValue(item.Entry.Source, out var latest))
            {
                item.RefreshFrom(latest);
            }
        }
    }

    private async void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _reference || (!_global && (_window.GameActive || LocalDirectoryChanged())) || sender is not Button { Tag: ExtensionItem item }
            || string.IsNullOrEmpty(item.Entry.Source))
        {
            return;
        }

        if (!await FluentDialogs.ConfirmAsync(_window, Strings.ExtensionsRemove,
                string.Format(Strings.ExtensionsRemoveConfirm, item.Name),
                Strings.CommonYes, Strings.CommonNo, danger: true))
        {
            return;
        }

        try
        {
            if (_global && !GlobalExtensionInstall.CanWrite())
                await GlobalExtensionInstall.RunArchiveElevatedAsync("remove", Path.GetFileName(item.Entry.Source));
            else
                _library.RemoveArchive(item.Entry.Source);
            ArchivesChanged?.Invoke(this, EventArgs.Empty);
            _session.Log("Removed " + item.Entry.Source);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            ShowError(failure.Message);
        }

        RefreshInstalled();
        RebuildBrowse();
    }

    private void ChooseVersionClick(object sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        var target = (button?.Tag as ExtensionItem)?.Entry.Id;
        ResolveVersions(target);
    }

    private void ResolveVersions(string? id)
    {
        var archives = VersionGroup.Scan(_library.Directory);
        var groups = VersionGroup.FromArchives(archives,
            _library.State.SelectedVersions());
        if (id is not null)
        {
            groups = groups.Where(group => group.Id == id).ToArray();
        }

        if (groups.Count == 0)
        {
            _ = _library.Entries();
            if (_library.VersionSelectionRequired)
            {
                ShowError(Strings.NoInstalledArchiveCanSatisfyThe);
            }

            return;
        }

        var dialog = new VersionDialog(groups, _window);
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            foreach (var archive in dialog.SelectedArchives)
            {
                _library.SelectVersion(archive);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
        }

        RefreshInstalled();
    }

    private async void ImportClick(object sender, RoutedEventArgs e)
    {

        var dialog = new OpenFileDialog
        {
            Title = Strings.ExtensionsImport,
            Filter = Strings.ExtensionsArchiveFilter + "|*.jar;*.zip|"
                     + Strings.ExtensionsJarFilter + "|*.jar",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(_window) != true)
        {
            return;
        }

        await ImportFilesAsync([dialog.FileName]);
    }

    internal bool IsImporting { get; private set; }

    internal async Task ImportFilesAsync(string[] paths)
    {
        if (IsImporting || _reference) return;
        if (!_global && (_window.GameActive || LocalDirectoryChanged()))
        {
            ShowError(Strings.ExitTheGameBeforeSwitchingFolders);
            return;
        }

        IsImporting = true;
        ImportButton.IsEnabled = false;
        try
        {
            InstalledSearch.Clear();
            foreach (var path in paths)
            {
                await ImportFileAsync(path, replace: false);
            }
        }
        finally
        {
            IsImporting = false;
            ImportButton.IsEnabled = true;
            ArchivesChanged?.Invoke(this, EventArgs.Empty);
            RefreshInstalled();
            RebuildBrowse();
        }
    }

    private bool LocalDirectoryChanged() => _session.HasGame
        && !Rwml.Win.Core.Config.LauncherSettings.SameDirectory(_library.Directory,
            Rwml.Win.Core.Launch.GameExtensionScope.LocalDirectory(_session.GameDirectory));

    private async Task ImportFileAsync(string path, bool replace)
    {
        try
        {
            if (_global && !GlobalExtensionInstall.CanWrite())
            {
                await GlobalExtensionInstall.RunArchiveElevatedAsync(replace ? "replace" : "import", path);
                return;
            }

            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                ExtensionPackReport report;
                using (var stream = File.OpenRead(path))
                {
                    report = await Task.Run(() => _library.ImportPack(stream, replace));
                }

                _session.Log("Imported pack " + Path.GetFileName(path) + ": "
                             + report.Installed + " installed, " + report.Skipped.Count + " skipped, "
                             + report.Failed.Count + " failed.");
                var summary = string.Format(Strings.ExtensionsPackSummary, report.Installed, report.Skipped.Count, report.Failed.Count);
                if (report.Failed.Count > 0)
                {
                    summary += Environment.NewLine + Strings.ExtensionsPackFailed + ": "
                               + string.Join("; ", report.Failed.Values);
                }

                FluentDialogs.ShowInfo(_window, Strings.ExtensionsPackTitle, summary,
                    Strings.CommonClose);
            }
            else
            {
                ExtensionEntry entry;
                using (var stream = File.OpenRead(path))
                {
                    entry = await Task.Run(() => _library.ImportArchive(stream, replace));
                }

                _session.Log("Imported " + entry.Id + " " + entry.Version + " from "
                             + Path.GetFileName(path));
            }
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException
            or UnauthorizedAccessException or ExtensionException or OperationCanceledException
            or System.ComponentModel.Win32Exception)
        {
            if (!replace && LooksLikeConflict(failure.Message))
            {
                var prompt = Path.GetFileName(path) + Environment.NewLine + Strings.ExtensionsReplaceConfirm;
                if (await FluentDialogs.ConfirmAsync(_window, Strings.ExtensionsReplace,
                    prompt, Strings.CommonYes, Strings.CommonNo))
                {
                    await ImportFileAsync(path, replace: true);
                }

                return;
            }

            ShowError(Path.GetFileName(path) + Environment.NewLine + failure.Message);
        }
    }

    internal static bool LooksLikeConflict(string message)
    {
        return message.Contains("already exists", StringComparison.OrdinalIgnoreCase)
               || message.Contains("newer version", StringComparison.OrdinalIgnoreCase)
               || message.Contains("occupied", StringComparison.OrdinalIgnoreCase)
               || message.Contains("Replace", StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshClick(object sender, RoutedEventArgs e)
    {
        RefreshInstalled();
        RebuildBrowse();
    }

    private void OpenExtensionsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_library.Directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _library.Directory,
                UseShellExecute = true,
            });
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private async void CatalogLoaded(object sender, RoutedEventArgs e)
    {
        if (_browseLoaded || _busy)
        {
            return;
        }

        await LoadBrowseAsync(refresh: false);
    }

    private async void BrowseRefreshClick(object sender, RoutedEventArgs e)
    {
        if (!_busy)
        {
            await LoadBrowseAsync(refresh: true);
        }
    }

    private async Task LoadBrowseAsync(bool refresh)
    {
        _busy = true;
        SetBusy(true);
        BrowseStatus.Text = Strings.ExtensionsBrowseLoading;
        BrowseProgress.Visibility = Visibility.Visible;
        BrowseProgress.IsIndeterminate = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            _catalog = refresh
                ? await _session.Repository.RefreshAsync(timeout.Token)
                : await _session.Repository.CatalogAsync(timeout.Token);
            _browseLoaded = true;
            BrowseStatus.Text = string.Empty;
            RebuildBrowse();
        }
        catch (OperationCanceledException)
        {
            _catalog = null;
            _browse.Clear();
            _updates = 0;
            UpdatesText.Text = string.Empty;
            BrowseStatus.Text = Strings.TheCatalogRequestTimedOutCheck;
            _session.Log("Repository request timed out.");
        }
        catch (Exception failure)
        {
            _catalog = null;
            _browse.Clear();
            _updates = 0;
            UpdatesText.Text = string.Empty;
            BrowseStatus.Text = string.Format(Strings.ExtensionsBrowseOffline, failure.Message);
            _session.Log("Repository unavailable: " + failure.Message);
        }
        finally
        {
            BrowseProgress.Visibility = Visibility.Collapsed;
            _busy = false;
            SetBusy(false);
        }
    }

    private void RebuildBrowse()
    {
        if (_catalog is null)
        {
            return;
        }

        _browse.Clear();
        foreach (var entry in _catalog.BrowseEntries()
                     .Where(entry => entry.Supports("jvm") && MatchesBrowse(entry))
                     .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
        {
            _installedVersions.TryGetValue(entry.Id, out var installed);
            var preview = _catalog.FindPreview(entry.Id) is not null
                          && _catalog.Find(entry.Id) is null;
            var supported = entry.ArtifactsFor("jvm").Any(artifact => artifact.Usable());
            _browse.Add(new BrowseItem(entry, installed, preview, supported));
        }

        _updates = _catalog.Entries.Count(entry => entry.Supports("jvm")
            && _installedVersions.TryGetValue(entry.Id, out var version)
            && ExtensionVersion.Compare(entry.Version, version) > 0);
        UpdatesText.Text = _updates > 0
            ? string.Format(Strings.ExtensionsUpdatesAvailable, _updates)
            : Strings.ExtensionsNoUpdates;
        UpdateAllButton.IsEnabled = !_busy && _updates > 0;
        if (_browse.Count == 0)
        {
            BrowseStatus.Text = Strings.ExtensionsBrowseEmpty;
        }
        else if (BrowseStatus.Text == Strings.ExtensionsBrowseEmpty)
        {
            BrowseStatus.Text = string.Empty;
        }
    }

    private bool MatchesBrowse(CatalogEntry entry)
    {
        if (_browseQuery.Length == 0)
        {
            return true;
        }

        return Contains(entry.Name, _browseQuery)
               || Contains(entry.Id, _browseQuery)
               || Contains(entry.Summary, _browseQuery)
               || Contains(entry.Description, _browseQuery)
               || entry.Tags.Any(tag => Contains(tag, _browseQuery));
    }

    private void BrowseSearchChanged(object sender, TextChangedEventArgs e)
    {
        _browseQuery = BrowseSearch.Text.Trim();
        RebuildBrowse();
    }

    private void InstallClick(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: BrowseItem item } || !item.CanInstall)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = (Button)sender,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var game in Rwml.Win.Core.Config.LauncherSettings.Load().Games)
        {
            var destination = new MenuItem
            {
                Header = new TextBlock { Text = string.Format(Strings.InstallToGame, game.Name) },
                ToolTip = Path.Combine(game.Directory, "extensions"),
            };
            destination.Click += async (_, _) => await InstallToAsync(item, game.Directory);
            menu.Items.Add(destination);
        }

        var global = new MenuItem { Header = Strings.InstallToGlobal,
            ToolTip = Rwml.Win.Core.Config.LauncherSettings.GlobalExtensionDirectory };
        global.Click += async (_, _) => await InstallToAsync(item, null);
        menu.Items.Add(global);
        ((Button)sender).ContextMenu = menu;
        menu.IsOpen = true;
    }

    private async Task InstallToAsync(BrowseItem item, string? gameDirectory)
    {
        if (_busy) return;
        _busy = true;
        SetBusy(true);
        try
        {
            if (item.IsPreview
            && !await FluentDialogs.ConfirmAsync(_window, Strings.ExtensionsPreviewWarningTitle,
                string.Format(Strings.ExtensionsPreviewWarning, item.Name, item.Version),
                Strings.ExtensionsConfirmPreview, Strings.CommonCancel))
                return;

            if (gameDirectory is not null && !Rwml.Win.Core.Game.GameLocator.IsGameDirectory(gameDirectory))
                throw new InvalidOperationException(Strings.ThisFolderDoesNotContainGame);

            BrowseProgress.Visibility = Visibility.Visible;
            BrowseProgress.IsIndeterminate = true;
            BrowseStatus.Text = string.Format(Strings.ExtensionsDownloading, item.Name);
            if (gameDirectory is null && !GlobalExtensionInstall.CanWrite())
            {
                await GlobalExtensionInstall.RunElevatedAsync(_session.Repository.Location, item);
                BrowseStatus.Text = string.Format(Strings.ExtensionsInstallDone, item.Name, item.Version);
                return;
            }

            using var repository = _session.OpenInstallRepository(gameDirectory);
            var progress = new TransferProgress((done, total, message) =>
                Dispatcher.BeginInvoke(new Action(() => ReportProgress(done, total, message))));
            var report = item.IsPreview
                ? await repository.InstallPreviewAsync(item.Id, item.Version, progress)
                : await repository.InstallAsync(item.Id, progress);
            HandleReport(item, report);
        }
        catch (Exception failure)
        {
            BrowseStatus.Text = string.Format(Strings.ExtensionsInstallFailed, item.Name, failure.Message);
            _session.Log("Install failed for " + item.Id + ": " + failure);
        }
        finally
        {
            BrowseProgress.Visibility = Visibility.Collapsed;
            _busy = false;
            SetBusy(false);
        }
    }

    private void HandleReport(BrowseItem item, InstallReport report)
    {
        _session.Log("Installed " + report.Id + " " + report.Version + ": "
                     + report.Imported.Count + " imported, " + report.Skipped.Count + " skipped, "
                     + report.Failed.Count + " failed.");
        if (report.Failed.Count > 0)
        {
            BrowseStatus.Text = string.Format(Strings.ExtensionsInstallPartial, report.Failed.Count, string.Join("; ", report.Failed.Values));
        }
        else if (report.Skipped.Count > 0)
        {
            BrowseStatus.Text = string.Format(Strings.ExtensionsInstallPartial, report.Skipped.Count, string.Join("; ", report.Skipped));
        }
        else
        {
            BrowseStatus.Text = string.Format(Strings.ExtensionsInstallDone, item.Name, item.Version);
        }

        RefreshInstalled();
        RebuildBrowse();
    }

    private async void UpdateAllClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _catalog is null || _updates == 0)
        {
            return;
        }

        var updates = _catalog.Entries
            .Where(entry => entry.Supports("jvm")
                            && _installedVersions.TryGetValue(entry.Id, out var version)
                            && ExtensionVersion.Compare(entry.Version, version) > 0)
            .ToArray();
        if (updates.Length == 0)
        {
            RebuildBrowse();
            return;
        }

        _busy = true;
        SetBusy(true);
        BrowseProgress.Visibility = Visibility.Visible;
        BrowseProgress.IsIndeterminate = true;
        var completed = 0;
        try
        {
            foreach (var entry in updates)
            {
                BrowseStatus.Text = string.Format(Strings.ExtensionsDownloading, entry.Name);
                var progress = new TransferProgress((done, total, message) =>
                    Dispatcher.BeginInvoke(new Action(() => ReportProgress(done, total, message))));
                try
                {
                    var report = await _session.Repository.InstallAsync(entry.Id, progress);
                    _session.Log("Updated " + report.Id + " to " + report.Version + ".");
                    completed++;
                }
                catch (Exception failure)
                {
                    _session.Log("Update failed for " + entry.Id + ": " + failure);
                }
            }

            BrowseStatus.Text = string.Format(Strings.ExtensionsUpdateDone, completed);
            RefreshInstalled();
            RebuildBrowse();
        }
        finally
        {
            BrowseProgress.Visibility = Visibility.Collapsed;
            _busy = false;
            SetBusy(false);
        }
    }

    private void ReportProgress(long done, long total, string message)
    {
        if (total > 0)
        {
            BrowseProgress.IsIndeterminate = false;
            BrowseProgress.Value = Math.Clamp(done * 100.0 / total, 0, 100);
        }
        else
        {
            BrowseProgress.IsIndeterminate = true;
        }

        BrowseStatus.Text = message;
    }

    private void SetBusy(bool busy)
    {
        // Only remote catalog work is blocked here. Importing and refreshing local archives stay
        // available: they never touch the network, and disabling them made the buttons look dead
        // whenever a repository request was slow or unreachable.
        BrowseSearch.IsEnabled = !busy;
        BrowseRefreshButton.IsEnabled = !busy;
        BrowseList.IsEnabled = !busy;
        UpdateAllButton.IsEnabled = !busy && _updates > 0;
        if (busy)
        {
            BrowseStatus.Text = Strings.ExtensionsWorking;
        }
    }

    private void HomepageClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BrowseItem item }
            || !Uri.TryCreate(item.Homepage, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true,
            });
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private static bool Contains(string? value, string query) =>
        value is not null && value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void ShowError(string message) =>
        FluentDialogs.ShowInfo(_window, Strings.CommonError, message, Strings.CommonClose);

    private sealed record InstalledSnapshot(
        IReadOnlyList<ExtensionEntry> Entries,
        IReadOnlyDictionary<string, int> Counts);
}
