using Rwml.Win.Launcher.Localization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Repository;
using Rwml.Win.Core.Versions;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages.Extensions;

public partial class RepositoryPage : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private readonly ObservableCollection<UpdateRow> _updates = new();
    private Catalog? _catalog;
    private bool _busy;
    private bool _loadPending;

    public RepositoryPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        InitializeComponent();
        UpdatesList.ItemsSource = _updates;
        SourceBox.Text = _session.Repository.Location.ToString();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable(RepositoryConfig.EnvironmentVariable)))
        {
            SourceStatus.Text = Strings.RWMLREPOSITORYINDEXIsSetAnd;
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_busy)
        {
            _loadPending = true;
            return;
        }

        _busy = true;
        SetBusy(true);
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        Status.Text = Strings.ExtensionsBrowseLoading;
        var repository = _session.Repository;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var cached = await repository.ReadCachedCatalogAsync(timeout.Token);
            if (!ReferenceEquals(repository, _session.Repository))
            {
                return;
            }

            if (cached is not null)
            {
                ShowCatalog(cached, repository);
            }

            var catalog = await repository.RefreshAsync(timeout.Token);
            if (ReferenceEquals(repository, _session.Repository))
            {
                ShowCatalog(catalog, repository);
                Status.Text = string.Empty;
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(repository, _session.Repository))
            {
                Status.Text = Strings.LoadingTheCatalogTimedOutTry;
            }
            _session.Log("Repository request timed out.");
        }
        catch (Exception failure)
        {
            if (ReferenceEquals(repository, _session.Repository))
            {
                Status.Text = string.Format(Strings.ExtensionsBrowseOffline, failure.Message);
            }
            _session.Log("Repository unavailable: " + failure);
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            _busy = false;
            SetBusy(false);
            await LoadPendingAsync();
        }
    }

    private async Task LoadPendingAsync()
    {
        if (_loadPending)
        {
            _loadPending = false;
            await LoadAsync();
        }
    }

    private void ShowCatalog(Catalog catalog, RepositoryClient repository)
    {
        _catalog = catalog;
        var generated = Display(catalog.GeneratedAt);
        CatalogInfo.Text = string.Format(Strings.CatalogInfo, catalog.Size, generated, repository.Location);
        RebuildUpdates();
    }

    private void ClearCatalog()
    {
        _catalog = null;
        _updates.Clear();
        CatalogInfo.Text = string.Empty;
        UpdatesInfo.Text = string.Empty;
        UpdatesInfo.Visibility = Visibility.Collapsed;
        UpdatesEmpty.Visibility = Visibility.Collapsed;
        Status.Text = Strings.NoCatalogLoadedClickRefreshTo;
    }

    private static string Display(string value) =>
        DateTimeOffset.TryParse(value, out var parsed)
            ? parsed.ToLocalTime().ToString("g")
            : (value.Length == 0 ? "—" : value);

    private void RebuildUpdates()
    {
        _updates.Clear();
        if (_catalog is null)
        {
            return;
        }

        IReadOnlyList<AvailableUpdate> updates;
        try
        {
            updates = RepositoryClient.AvailableUpdates(_catalog.Entries,
                _session.Library.Entries(), _session.Repository.Platform);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _session.Log("Could not read installed extensions: " + failure.Message);
            updates = Array.Empty<AvailableUpdate>();
        }

        foreach (var update in updates)
        {
            _updates.Add(new UpdateRow(update));
        }

        UpdatesInfo.Text = _updates.Count == 0
            ? string.Empty
            : string.Format(Strings.ExtensionsUpdatesAvailable, _updates.Count);
        UpdatesInfo.Visibility = _updates.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdatesEmpty.Visibility = _updates.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateAllButton.IsEnabled = !_busy && _updates.Count > 0;
    }

    private void SetBusy(bool busy)
    {
        // Editing the address, saving it and opening the data folder are local actions that must
        // stay available while a catalog request is in flight.
        RefreshButton.IsEnabled = !busy;
        UpdatesList.IsEnabled = !busy;
        UpdateAllButton.IsEnabled = !busy && _updates.Count > 0;
    }

    private async void SaveSourceClick(object sender, RoutedEventArgs e)
    {
        var value = SourceBox.Text.Trim();
        if (value.Length == 0)
        {
            SourceStatus.Text = Strings.EnterACatalogAddressFirst;
            return;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            SourceStatus.Text = Strings.TheCatalogAddressMustBeAn;
            return;
        }

        try
        {
            _session.UseRepositoryIndex(value);
            SourceBox.Text = _session.Repository.Location.ToString();
            ClearCatalog();
            SourceStatus.Text = Strings.CatalogAddressSaved;
            await LoadAsync();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            SourceStatus.Text = failure.Message;
        }
    }

    private async void ResetSourceClick(object sender, RoutedEventArgs e)
    {
        SourceBox.Text = RepositoryConfig.DefaultIndex;
        try
        {
            _session.UseRepositoryIndex(RepositoryConfig.DefaultIndex);
            ClearCatalog();
            SourceStatus.Text = Strings.TheDefaultCatalogIsInUse;
            await LoadAsync();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            SourceStatus.Text = failure.Message;
        }
    }

    private void CacheFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_session.DataDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _session.DataDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await LoadAsync();

    private async void UpdateClick(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: UpdateRow row })
        {
            return;
        }

        await InstallAsync(row.Id);
    }

    private async void UpdateAllClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _updates.Count == 0)
        {
            return;
        }

        foreach (var row in _updates.ToArray())
        {
            await InstallAsync(row.Id);
        }
    }

    private async Task InstallAsync(string id)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        SetBusy(true);
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        try
        {
            var progress = new TransferProgress((done, total, message) =>
                Dispatcher.BeginInvoke(new Action(() => ReportProgress(done, total, message))));
            var report = await _session.Repository.InstallAsync(id, progress);
            _session.Log("Installed " + report.Id + " " + report.Version + ": "
                         + report.Imported.Count + " imported, " + report.Skipped.Count
                         + " skipped, " + report.Failed.Count + " failed.");
            Status.Text = report.Failed.Count == 0
                ? string.Format(Strings.ExtensionsInstallDone, report.Id, report.Version)
                : string.Format(Strings.ExtensionsInstallPartial, report.Failed.Count, string.Join("; ", report.Failed.Values));
        }
        catch (Exception failure)
        {
            Status.Text = string.Format(Strings.ExtensionsInstallFailed, id, failure.Message);
            _session.Log("Update failed for " + id + ": " + failure);
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            _busy = false;
            RebuildUpdates();
            SetBusy(false);
            await LoadPendingAsync();
        }
    }

    private void ReportProgress(long done, long total, string message)
    {
        if (total > 0)
        {
            Progress.IsIndeterminate = false;
            Progress.Value = Math.Clamp(done * 100.0 / total, 0, 100);
        }
        else
        {
            Progress.IsIndeterminate = true;
        }

        Status.Text = message;
    }

    private void ShowError(string message) =>
        FluentDialogs.ShowInfo(_window, Strings.CommonError, message, Strings.CommonClose);
}

public sealed class UpdateRow
{
    public UpdateRow(AvailableUpdate update)
    {
        Id = update.Id;
        Name = update.Entry.Name;
        Versions = string.Format(Strings.UpdateVersions, update.InstalledVersion, update.Entry.Version);
        UpdateText = Strings.ExtensionsUpdate;
    }

    public string Id { get; }

    public string Name { get; }

    public string Versions { get; }

    public string UpdateText { get; }
}
