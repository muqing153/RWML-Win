using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Launch;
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
    private Catalog? _catalog;
    private Catalog? _displayCatalog;
    private Uri? _loadedSource;
    private IReadOnlyList<ExtensionInstallTarget> _targets = [];
    private IReadOnlyList<(ExtensionInstallTarget Target, AvailableUpdate Update)> _availableUpdates = [];
    private bool _busy;
    private bool _browseLoaded;
    private string _browseQuery = string.Empty;
    private int _updates;
    private IReadOnlyList<BrowseItem> _browseRows = [];
    private sealed record CategoryFilter(string Label, string? Value);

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
            _targets = await Task.Run(_session.ReadExtensionInstallTargets);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _targets = [];
            _session.Log("Could not read extensions: " + failure.Message);
        }
    }

    private ExtensionInstallTarget? FindInstallTarget(string? directory) =>
        _targets.FirstOrDefault(target => directory is null ? target.Directory is null
            : LauncherSettings.SameDirectory(target.Directory, directory));

    private static string? InstalledVersion(ExtensionInstallTarget? target, string id)
    {
        string? latest = null;
        if (target is null) return latest;

        foreach (var entry in target.Entries)
        {
            if (!entry.BuiltIn && entry.Id == id && entry.Version.Length > 0
                && (latest is null || ExtensionVersion.Compare(entry.Version, latest) > 0))
            {
                latest = entry.Version;
            }
        }

        return latest;
    }

    private static bool HasUpdate(ExtensionInstallTarget? target, CatalogEntry? release) =>
        target is not null && release is not null
        && RepositoryClient.AvailableUpdates([release], target.Entries, "jvm").Count > 0;

    private static string? InstallDirectory(GameProfile? game) =>
        game is { ExtensionDirectoryOverride: null } ? game.Directory : null;

    private async void CatalogLoaded(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        if (!_browseLoaded || _loadedSource != _session.Repository.Location)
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
            var repository = _session.Repository;
            var catalog = refresh
                ? await repository.RefreshAsync(timeout.Token)
                : await repository.CatalogAsync(timeout.Token);
            var displayCatalog = await repository.BrowseCatalogAsync(catalog, timeout.Token);
            _catalog = catalog;
            _displayCatalog = displayCatalog;
            _loadedSource = repository.Location;
            _browseLoaded = true;
            BrowseStatus.Text = string.Empty;
            RebuildBrowse();
        }
        catch (OperationCanceledException)
        {
            _catalog = null;
            _displayCatalog = null;
            _browseLoaded = false;
            _browseRows = [];
            _browse.Clear();
            _updates = 0;
            UpdatesText.Text = string.Empty;
            BrowseStatus.Text = Strings.TheCatalogRequestTimedOutCheck;
            _session.Log("Repository request timed out.");
        }
        catch (Exception failure)
        {
            _catalog = null;
            _displayCatalog = null;
            _browseLoaded = false;
            _browseRows = [];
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
        if (_catalog is null || _displayCatalog is null)
        {
            return;
        }

        _availableUpdates = _targets.SelectMany(target =>
            RepositoryClient.AvailableUpdates(_catalog.Entries, target.Entries, "jvm")
                .Select(update => (target, update))).ToArray();
        _updates = _availableUpdates.Select(item => item.Update.Id).Distinct(StringComparer.Ordinal).Count();
        var defaultTarget = FindInstallTarget(InstallDirectory(LauncherSettings.Load().DefaultGame));

        var rows = new List<BrowseItem>();
        foreach (var entry in _displayCatalog.BrowseEntries()
                     .Where(entry => entry.Supports("jvm")))
        {
            var installed = InstalledVersion(defaultTarget, entry.Id);
            var stable = _catalog.Find(entry.Id);
            var release = stable ?? _catalog.FindPreview(entry.Id);
            var artifacts = release?.ArtifactsFor("jvm");
            var supported = artifacts is { Count: > 0 } && artifacts.All(artifact => artifact.Usable());
            rows.Add(new BrowseItem(entry, installed, stable is null && release is not null,
                supported, release?.Version, HasUpdate(defaultTarget, release)));
        }

        _browseRows = rows.OrderByDescending(row => row.HasUpdate)
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        var selectedCategory = BrowseCategoryFilter.SelectedValue as string;
        var categories = rows.SelectMany(row => row.Entry.Categories)
            .Where(category => !string.IsNullOrWhiteSpace(category))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(category => category, StringComparer.CurrentCultureIgnoreCase)
            .Select(category => new CategoryFilter(category, category)).ToArray();
        BrowseCategoryFilter.ItemsSource = new[] { new CategoryFilter(Strings.ExtensionsFilterAll, null) }.Concat(categories);
        BrowseCategoryFilter.SelectedItem = categories.FirstOrDefault(category =>
            string.Equals(category.Value, selectedCategory, StringComparison.OrdinalIgnoreCase));
        if (BrowseCategoryFilter.SelectedIndex < 0) BrowseCategoryFilter.SelectedIndex = 0;

        UpdatesText.Text = _updates > 0
            ? string.Format(Strings.ExtensionsUpdatesAvailable, _updates)
            : Strings.ExtensionsNoUpdates;
        UpdateAllButton.IsEnabled = !_busy && _updates > 0;
        ApplyBrowseFilters();
    }

    private void ApplyBrowseFilters()
    {
        if (_displayCatalog is null || BrowseCategoryFilter is null || BrowseStatusFilter is null) return;
        var category = BrowseCategoryFilter.SelectedValue as string;
        var status = BrowseStatusFilter.SelectedIndex;
        _browse.Clear();
        foreach (var row in _browseRows.Where(row => MatchesBrowse(row.Entry)
                     && (category is null || row.Entry.Categories.Contains(category, StringComparer.OrdinalIgnoreCase))
                     && (status switch
                     {
                         1 => row.InstalledVersion is not null,
                         2 => row.InstalledVersion is null,
                         3 => row.HasUpdate,
                         _ => true,
                     })))
            _browse.Add(row);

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
               || entry.Tags.Concat(entry.Categories).Concat(entry.Platforms).Any(value => Contains(value, _browseQuery));
    }

    private void BrowseSearchChanged(object sender, TextChangedEventArgs e)
    {
        _browseQuery = BrowseSearch.Text.Trim();
        ApplyBrowseFilters();
    }

    private void BrowseFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyBrowseFilters();

    private void InstallClick(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: BrowseItem item } button || !item.CanInstall || _catalog is null)
        {
            return;
        }

        var release = item.IsPreview ? _catalog.FindPreview(item.Id) : _catalog.Find(item.Id);
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        foreach (var game in LauncherSettings.Load().Games)
            AddDestination(game.Name, game.Directory);

        AddDestination(Strings.GlobalExtensions, null);
        button.ContextMenu = menu;
        menu.IsOpen = true;

        void AddDestination(string name, string? directory)
        {
            var canInstall = directory is null || GameInstaller.HasRwmlEngine(directory);
            var target = FindInstallTarget(directory);
            var installed = InstalledVersion(target, item.Id);
            var action = BrowseItem.GetActionText(installed, HasUpdate(target, release));
            var destination = new MenuItem
            {
                Header = new TextBlock { Text = $"【{name}】{(canInstall ? action : Strings.RwmlEngineRequiredForExtensions)}" },
                IsEnabled = canInstall,
                ToolTip = !canInstall ? Strings.RwmlEngineRequiredForExtensions
                    : directory is null ? LauncherSettings.GlobalExtensionDirectory : GameExtensionScope.LocalDirectory(directory),
            };
            destination.Click += async (_, _) => await InstallToAsync(item, directory);
            menu.Items.Add(destination);
        }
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

            if (gameDirectory is not null && !GameLocator.IsSupportedDirectory(gameDirectory))
                throw new InvalidOperationException(Strings.ThisFolderDoesNotContainGame);
            if (gameDirectory is not null && !GameInstaller.HasRwmlEngine(gameDirectory))
                throw new InvalidOperationException(Strings.RwmlEngineRequiredForExtensions);

            BrowseProgress.Visibility = Visibility.Visible;
            BrowseProgress.IsIndeterminate = true;
            BrowseStatus.Text = string.Format(Strings.ExtensionsDownloading, item.Name);
            if (gameDirectory is null && !GlobalExtensionInstall.CanWrite())
            {
                await GlobalExtensionInstall.RunElevatedAsync(_session.Repository.Location,
                    item.Id, item.IsPreview ? item.InstallVersion : string.Empty);
                BrowseStatus.Text = string.Format(Strings.ExtensionsInstallDone, item.Name, item.InstallVersion);
                await RefreshInstalledVersionsAsync();
                RebuildBrowse();
                return;
            }

            using var repository = _session.OpenInstallRepository(gameDirectory);
            var progress = new TransferProgress((done, total, message) =>
                Dispatcher.BeginInvoke(new Action(() => ReportProgress(done, total, message))));
            var report = item.IsPreview
                ? await repository.InstallPreviewAsync(item.Id, item.InstallVersion, progress)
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

    private async void UpdateAllClick(object sender, RoutedEventArgs e) =>
        await UpdateItemsAsync(_availableUpdates);

    private async Task UpdateItemsAsync(IReadOnlyList<(ExtensionInstallTarget Target, AvailableUpdate Update)> updates)
    {
        if (_busy || updates.Count == 0) return;

        _busy = true;
        SetBusy(true);
        BrowseProgress.Visibility = Visibility.Visible;
        BrowseProgress.IsIndeterminate = true;
        var completed = 0;
        var failures = new List<string>();
        try
        {
            var progress = new TransferProgress((done, total, message) =>
                Dispatcher.BeginInvoke(new Action(() => ReportProgress(done, total, message))));
            foreach (var (target, update) in updates)
            {
                try
                {
                    var report = await _session.UpdateExtensionAsync(update.Id, target.Directory, progress);
                    if (report is { Failed.Count: > 0 })
                        failures.Add(target.Name + " · " + update.Entry.Name + " — " + string.Join("; ", report.Failed.Values));
                    else
                        completed++;
                }
                catch (Exception failure)
                {
                    failures.Add(target.Name + " · " + update.Entry.Name + " — " + failure.Message);
                    _session.Log("Update failed for " + update.Id + ": " + failure);
                }
            }

            BrowseStatus.Text = failures.Count == 0
                ? string.Format(Strings.ExtensionsUpdateDone, completed)
                : string.Format(Strings.ExtensionsInstallPartial, failures.Count, string.Join("\n", failures));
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
        BrowseStatusFilter.IsEnabled = !busy;
        BrowseCategoryFilter.IsEnabled = !busy;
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
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = RepositoryConfig.OfficialWebsite,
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
