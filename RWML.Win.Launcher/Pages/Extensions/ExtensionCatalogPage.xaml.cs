using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Repository;
using Rwml.Win.Core.Versions;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Localization;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages.Extensions;

public sealed partial class ExtensionCatalogPage : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private readonly ObservableCollection<BrowseItem> _browse = new();
    private readonly Dictionary<string, string> _installedVersions = new(StringComparer.Ordinal);
    private Catalog? _catalog;
    private bool _busy;
    private bool _browseLoaded;
    private string _browseQuery = string.Empty;
    private int _updates;

    public ExtensionCatalogPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        InitializeComponent();
        BrowseList.ItemsSource = _browse;
        Loaded += CatalogLoaded;
    }

    private async Task RefreshInstalledVersionsAsync()
    {
        try
        {
            var entries = await Task.Run(_session.Library.Entries);
            RebuildInstalledVersions(entries);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _installedVersions.Clear();
            _session.Log("Could not read extensions: " + failure.Message);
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

    private async void CatalogLoaded(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        if (!_browseLoaded)
        {
            await LoadBrowseAsync(refresh: false);
            return;
        }

        _busy = true;
        SetBusy(true);
        try
        {
            await RefreshInstalledVersionsAsync();
            BrowseStatus.Text = string.Empty;
        }
        finally
        {
            _busy = false;
            SetBusy(false);
            RebuildBrowse();
        }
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
        try
        {
            await RefreshInstalledVersionsAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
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
                await GlobalExtensionInstall.RunElevatedAsync(_session.Repository.Location,
                    item.Id, item.IsPreview ? item.Version : string.Empty);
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
            await RefreshInstalledVersionsAsync();
            RebuildBrowse();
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
            await RefreshInstalledVersionsAsync();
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

}
