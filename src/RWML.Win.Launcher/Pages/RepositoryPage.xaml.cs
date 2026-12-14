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

namespace Rwml.Win.Launcher.Pages;

public partial class RepositoryPage : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private readonly UiText _text;
    private readonly ObservableCollection<UpdateRow> _updates = new();
    private Catalog? _catalog;
    private bool _busy;
    private bool _loaded;

    public RepositoryPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        _text = session.Text;
        InitializeComponent();
        UpdatesList.ItemsSource = _updates;
        ApplyLabels();
        SourceBox.Text = _session.Repository.Location.ToString();
        Loaded += OnLoaded;
    }

    private void ApplyLabels()
    {
        PageTitle.Text = _text.T("Extension repository", "扩展仓库");
        PageSubtitle.Text = _text.T(
            "Choose where the catalog comes from, refresh it, and install updates in one place.",
            "选择目录来源、刷新缓存，并在此处集中安装更新。");
        SourceTitle.Text = _text.T("Catalog address", "目录地址");
        SourceHint.Text = _text.T(
            "The catalog must be served over HTTPS. RWML downloads extension archives only when their SHA-256 digest matches.",
            "目录必须通过 HTTPS 提供。只有 SHA-256 摘要匹配时才会安装扩展档案。");
        SaveSourceButton.Content = _text.M("launcher.jvmSave");
        ResetSourceButton.Content = _text.T("Use default", "恢复默认");
        CacheFolderButton.Content = _text.T("Open data folder", "打开数据目录");
        CatalogTitle.Text = _text.T("Catalog cache", "目录缓存");
        RefreshButton.Content = _text.M("extensions.browseRefresh");
        UpdatesTitle.Text = _text.T("Available updates", "可用更新");
        UpdateAllButton.Content = _text.M("extensions.updateAll");
        UpdatesInfo.Text = _text.T("Checking the catalog…", "正在检查目录…");
        UpdatesEmpty.Text = _text.M("extensions.noUpdates");
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        if (!string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable(RepositoryConfig.EnvironmentVariable)))
        {
            SourceStatus.Text = _text.T(
                "RWML_REPOSITORY_INDEX is set and overrides this value for this session.",
                "当前会话由环境变量 RWML_REPOSITORY_INDEX 覆盖此地址。");
        }

        // Do not fetch on open: an unreachable catalog would leave the page stuck in "loading".
        // The user starts the transfer explicitly with Refresh.
        Status.Text = _text.T("Click refresh to load the catalog.", "点击刷新加载目录。");
        UpdatesInfo.Text = _text.T("Catalog not loaded yet.", "目录尚未加载。");
        UpdatesEmpty.Visibility = Visibility.Collapsed;
    }

    private async Task LoadAsync(bool refresh)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        SetBusy(true);
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        Status.Text = _text.M("extensions.browseLoading");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            _catalog = refresh
                ? await _session.Repository.RefreshAsync(timeout.Token)
                : await _session.Repository.CatalogAsync(timeout.Token);
            CatalogInfo.Text = _text.T(
                _catalog.Size + " extensions · generated " + Display(_catalog.GeneratedAt)
                + " · " + _session.Repository.Location,
                _catalog.Size + " 个扩展 · 生成于 " + Display(_catalog.GeneratedAt)
                + " · " + _session.Repository.Location);
            Status.Text = _text.F("extensions.repositoryCache", Display(_catalog.GeneratedAt));
            RebuildUpdates();
        }
        catch (OperationCanceledException)
        {
            _catalog = null;
            _updates.Clear();
            UpdatesEmpty.Visibility = Visibility.Visible;
            UpdatesInfo.Text = string.Empty;
            CatalogInfo.Text = string.Empty;
            Status.Text = _text.T("The catalog request timed out. Check the address and try again.",
                "目录请求超时，请检查地址后重试。");
            _session.Log("Repository request timed out.");
        }
        catch (Exception failure)
        {
            _catalog = null;
            _updates.Clear();
            UpdatesEmpty.Visibility = Visibility.Visible;
            UpdatesInfo.Text = string.Empty;
            CatalogInfo.Text = string.Empty;
            Status.Text = _text.F("extensions.browseOffline", failure.Message);
            _session.Log("Repository unavailable: " + failure);
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            _busy = false;
            SetBusy(false);
        }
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
            _updates.Add(new UpdateRow(update, _text));
        }

        UpdatesInfo.Text = _updates.Count == 0
            ? _text.M("extensions.noUpdates")
            : _text.F("extensions.updatesAvailable", _updates.Count);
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
            SourceStatus.Text = _text.T("Enter a catalog address first.", "请先输入目录地址。");
            return;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            SourceStatus.Text = _text.T("The catalog address must be an absolute HTTPS URL.",
                "目录地址必须是完整的 HTTPS 地址。");
            return;
        }

        try
        {
            _session.UseRepositoryIndex(value);
            SourceBox.Text = _session.Repository.Location.ToString();
            _catalog = null;
            _updates.Clear();
            if (_busy)
            {
                SourceStatus.Text = _text.T(
                    "Catalog address saved; refresh when the current load finishes.",
                    "目录地址已保存，当前加载完成后请刷新。");
                return;
            }

            SourceStatus.Text = _text.T("Catalog address saved.", "目录地址已保存。");
            await LoadAsync(refresh: true);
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
            _catalog = null;
            _updates.Clear();
            if (_busy)
            {
                SourceStatus.Text = _text.T(
                    "The default catalog is in use; refresh when the current load finishes.",
                    "已恢复默认目录，当前加载完成后请刷新。");
                return;
            }

            SourceStatus.Text = _text.T("The default catalog is in use.", "已恢复默认目录。");
            await LoadAsync(refresh: true);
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

    private async void RefreshClick(object sender, RoutedEventArgs e) => await LoadAsync(refresh: true);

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
                ? _text.F("extensions.installDone", report.Id, report.Version)
                : _text.F("extensions.installPartial", report.Failed.Count,
                    string.Join("; ", report.Failed.Values));
        }
        catch (Exception failure)
        {
            Status.Text = _text.F("extensions.installFailed", id, failure.Message);
            _session.Log("Update failed for " + id + ": " + failure);
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            _busy = false;
            RebuildUpdates();
            SetBusy(false);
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
        MessageDialog.ShowInfo(_window, _text.M("common.error"), message, _text.M("common.close"));
}

public sealed class UpdateRow
{
    public UpdateRow(AvailableUpdate update, UiText text)
    {
        Id = update.Id;
        Name = update.Entry.Name;
        Versions = text.T(
            "Installed " + update.InstalledVersion + " → " + update.Entry.Version,
            "已安装 " + update.InstalledVersion + " → " + update.Entry.Version);
        UpdateText = text.M("extensions.update");
    }

    public string Id { get; }

    public string Name { get; }

    public string Versions { get; }

    public string UpdateText { get; }
}
