using Rwml.Win.Launcher.Localization;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Launch;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages;

public partial class LaunchPage : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private readonly ExtensionLoadHistory _history;
    private readonly System.Windows.Threading.DispatcherTimer _logTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _busy;
    internal bool IsActive => _busy;
    internal bool IsRunning { get; private set; }
    private LaunchMonitor? _activeLaunch;
    private bool _cancelled;
    private bool _restartRequested;
    private CancellationTokenSource? _preparation;
    private bool _loaded;

    public LaunchPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        _history = new ExtensionLoadHistory(session.DataDirectory, session.Log);
        InitializeComponent();
        _logTimer.Tick += (_, _) =>
        {
            if (LogExpander.IsExpanded && _activeLaunch is not null && LaunchLog.SelectionLength == 0)
                UpdateLog(_activeLaunch.RecentLog);
        };
        ApplyLabels();
        LoadJvm();
        RefreshAll();
        Loaded += OnLoaded;
    }

    private void ApplyLabels()
    {
        CopyLogButton.Content = Strings.CopyAll;
        PageTitle.Text = Strings.ReadyToPlay;
        StartButton.Content = Strings.LauncherStart;
    }

    private void LoadJvm()
    {
        var file = Path.Combine(_session.DataDirectory, JvmSettings.FileName);
        try
        {
            var settings = JvmSettings.Load(file);
            MaxHeapBox.Text = settings.MaximumHeap == 0 ? string.Empty : settings.MaximumHeap.ToString();
            InitialHeapBox.Text = settings.InitialHeap == 0 ? string.Empty : settings.InitialHeap.ToString();
            StackBox.Text = settings.ThreadStack == 0 ? string.Empty : settings.ThreadStack.ToString();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _session.Log("Could not read JVM options: " + failure.Message);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            if (_busy) RefreshBadges(SafeEntries(), _session.FindJavaHome());
            else RefreshAll();
            return;
        }

        _loaded = true;
        if (_session.Library.VersionSelectionRequired && !_session.VersionPrompted)
        {
            _session.VersionPrompted = true;
            Dispatcher.BeginInvoke(new Action(() => ResolveVersions()));
        }
    }

    private void RefreshAll()
    {
        var java = _session.FindJavaHome();
        RefreshBadges(SafeEntries(), java);

        GamePathText.Text = Strings.GamePathLabel + _session.GameDirectory;
        JavaPathText.Text = java is not null
            ? Strings.JavaPathLabel + java
            : Strings.Java25Missing;

        StartHint.Text = string.Empty;
        var pending = _session.Library.VersionSelectionRequired;
        if (pending)
        {
            NoticeBorder.Visibility = Visibility.Visible;
            NoticeText.Text = Strings.ExtensionsChooseVersionRequired;
            ChooseVersionButton.Visibility = Visibility.Visible;
        }
        else
        {
            NoticeBorder.Visibility = Visibility.Collapsed;
        }

        if (!_session.HasGameExecutable)
        {
            StartHint.Text = Strings.RustedWarfare64ExeIsMissing;
        }

        if (!_busy) StartButton.IsEnabled = _session.HasGameExecutable;
    }

    private void RefreshBadges(IReadOnlyList<ExtensionEntry> entries, string? java)
    {
        BadgePanel.Children.Clear();
        AddBadge(Strings.GameFilesVerified,
            _session.HasGameExecutable ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush");
        AddBadge(java is not null ? "Java " + JavaRuntime.VersionOf(java) : Strings.Java25Missing,
            java is not null ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");

        var snapshot = entries.Select(entry => (entry, ExtensionLoadHistory.Key(entry))).ToArray();
        var outcome = _history.ResultFor(ConfigurationKey(snapshot));
        var enabled = entries.Count(ExtensionLoadHistory.Enabled);
        var badge = AddBadge($"{entries.Count}/{enabled}" + Strings.EnabledCountSuffix, StatusBrush(outcome));
        if (entries.Count > 0)
        {
            var details = new StackPanel();
            var statuses = entries.Select(entry => (Entry: entry, State: _history.State(entry)));
            foreach (var (entry, status) in statuses.OrderByDescending(item => item.State))
            {
                var label = status switch
                {
                    LoadState.Failed => Strings.Failed,
                    LoadState.Passed => Strings.Passed,
                    _ => ExtensionLoadHistory.Enabled(entry) ? Strings.Pending : Strings.Disabled,
                };
                var name = entry.FileName.Length == 0 ? entry.Name : entry.FileName;
                var row = new TextBlock
                {
                    Text = $"{label}  {name}",
                    MaxWidth = 480,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 2),
                };
                if (StatusBrush(status) is string brush) row.SetResourceReference(TextBlock.ForegroundProperty, brush);
                details.Children.Add(row);
            }
            badge.ToolTip = details;
        }

        var entryInstalled = _session.IsEntryInstalled();
        AddBadge(entryInstalled ? Strings.SteamEntryInstalled : Strings.LauncherIsNotTheGameEntry,
            entryInstalled ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
    }

    private string ConfigurationKey(IEnumerable<(ExtensionEntry Entry, string Key)> snapshot)
    {
        IReadOnlyList<string> options;
        try
        {
            options = JvmSettings.Load(Path.Combine(_session.DataDirectory, JvmSettings.FileName)).Options();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            options = ["unreadable"];
        }

        return ExtensionLoadHistory.ConfigurationKey(snapshot, _session.GameJar,
            _session.Library.State.SelectedResourcePack(), options);
    }

    private IReadOnlyList<Rwml.Win.Core.Extensions.ExtensionEntry> SafeEntries()
    {
        try
        {
            return _session.Library.Entries();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _session.Log("Could not read extensions: " + failure.Message);
            return Array.Empty<Rwml.Win.Core.Extensions.ExtensionEntry>();
        }
    }

    private static string? StatusBrush(LoadState state) => state switch
    {
        LoadState.Passed => "SystemFillColorSuccessBrush",
        LoadState.Failed => "SystemFillColorCriticalBrush",
        _ => null,
    };

    private Border AddBadge(string label, string? brushKey)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var dot = new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (brushKey is null)
        {
            dot.Background = Brushes.Gray;
        }
        else
        {
            dot.SetResourceReference(Border.BackgroundProperty, brushKey);
        }

        var text = new TextBlock { Text = label, FontSize = 12 };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        content.Children.Add(dot);
        content.Children.Add(text);

        var badge = new Border { Style = (Style)FindResource("Pill"), Child = content };
        BadgePanel.Children.Add(badge);
        return badge;
    }

    private async void StartClick(object sender, RoutedEventArgs e)
    {
        if (IsRunning)
        {
            await ConfirmRestartAsync();
            return;
        }
        if (_busy)
        {
            if (_activeLaunch is null)
            {
                _preparation?.Cancel();
                StartButton.IsEnabled = false;
                return;
            }
            if (_activeLaunch.Process.HasExited) return;
            try
            {
                _activeLaunch.Process.Kill(entireProcessTree: true);
                _cancelled = true;
                StartButton.IsEnabled = false;
            }
            catch (Exception failure)
            {
                ShowError(failure.Message);
            }
            return;
        }

        if (!CanStartGame()) return;

        do
        {
            _restartRequested = false;
            await RunGameAsync();
        }
        while (_restartRequested);
    }

    private async Task ConfirmRestartAsync()
    {
        if (_activeLaunch is not { } monitor || !StartButton.IsEnabled) return;

        StartButton.IsEnabled = false;
        try
        {
            if (!await FluentDialogs.ConfirmAsync(_window, Strings.RestartGame,
                Strings.RestartGameConfirmation, Strings.Restart, Strings.CommonCancel, danger: true))
            {
                return;
            }

            if (_activeLaunch != monitor || monitor.Process.HasExited || !CanStartGame()) return;
            if (_activeLaunch != monitor || monitor.Process.HasExited) return;

            monitor.Process.Kill(entireProcessTree: true);
            _restartRequested = true;
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
        finally
        {
            if (_activeLaunch == monitor && !_restartRequested)
            {
                StartButton.IsEnabled = true;
            }
        }
    }

    private bool CanStartGame()
    {
        if (!TrySaveJvm(notify: false)) return false;

        if (_session.Library.VersionSelectionRequired && !ResolveVersions())
        {
            RefreshAll();
            return false;
        }

        if (!_session.HasGameExecutable)
        {
            ShowError(Strings.RustedWarfare64ExeWasNot);
            return false;
        }

        return true;
    }

    private async Task RunGameAsync()
    {
        var snapshot = SafeEntries().Select(entry => (entry, ExtensionLoadHistory.Key(entry))).ToArray();
        var configuration = ConfigurationKey(snapshot);
        void RecordResult(LoadState result)
        {
            _history.Record(configuration, result, snapshot,
                _activeLaunch?.LoadedIds ?? [], _activeLaunch?.Problems ?? []);
            RefreshBadges(SafeEntries(), _session.FindJavaHome());
        }

        LaunchLog.Clear();
        LogExpander.IsExpanded = false;
        CopyLogButton.Content = Strings.CopyAll;
        using var preparation = new CancellationTokenSource();
        _preparation = preparation;
        _busy = true;
        _cancelled = false;
        StartButton.Content = Strings.CancelLaunch;
        StartButton.IsEnabled = true;
        LoadingPanel.Visibility = Visibility.Visible;
        ProgressBar.Visibility = Visibility.Visible;
        ProgressBar.Value = 0;
        ProgressBar.IsIndeterminate = true;
        ProgressText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        ProgressText.Text = Strings.LauncherLoading;
        PercentText.Text = "";
        StageTitle.Text = Strings.PreparingJava;
        StartHint.Text = string.Empty;

        try
        {
            using var job = GameProcessJob.Create(_session.Log);
            var javaProgress = new Progress<JavaProgress>(update =>
            {
                if (_preparation != preparation || _activeLaunch is not null) return;
                ProgressText.Text = update.Stage;
                ProgressBar.IsIndeterminate = update.Total <= 0;
                ProgressBar.Value = update.Percent;
                PercentText.Text = update.Total > 0 ? update.Percent + "%" : "";
            });
            using var monitor = await LaunchService.StartGameAsync(_session.GameDirectory,
                _session.ForwardedArguments, _session.Log, javaProgress, preparation.Token);
            ProgressBar.Value = 0;
            ProgressBar.IsIndeterminate = true;
            PercentText.Text = "";
            StageTitle.Text = Strings.StartingRWML;
            ProgressText.Text = Strings.LauncherLoading;
            _activeLaunch = monitor;
            _logTimer.Start();
            job?.Assign(monitor.Process, _session.Log);
            monitor.ProgressChanged += progress => Dispatcher.BeginInvoke(() =>
            {
                if (_activeLaunch == monitor && !_cancelled && !IsRunning) OnStagingProgress(progress);
            });
            monitor.LineRead += line =>
            {
                if (line.StartsWith("[rwml]", StringComparison.Ordinal)
                    || line.StartsWith("[rwml:1]", StringComparison.Ordinal)
                    || line.StartsWith("[builtin]", StringComparison.Ordinal))
                {
                    _session.Log(line);
                }
            };

            var outcome = await monitor.WaitForStagingAsync();
            while (outcome.TimedOut && !_cancelled)
            {
                ProgressBar.IsIndeterminate = true;
                ProgressText.Text = Strings.StillWaitingForTheGame;
                outcome = await monitor.WaitForStagingAsync();
            }

            if (_cancelled)
            {
                await monitor.Completion;
                LoadingPanel.Visibility = Visibility.Collapsed;
                StartHint.Text = Strings.LaunchCancelled;
                return;
            }

            _logTimer.Stop();
            if (outcome.Problems.Count > 0)
            {
                RecordResult(LoadState.Failed);
                ShowLaunchFailure(string.Join(Environment.NewLine, outcome.Problems));
                return;
            }

            if (outcome.Exited && !outcome.Completed)
            {
                throw new InvalidOperationException(Strings.TheGameExitedBeforeItWas + (outcome.ExitCode is int code ? " (" + code + ")" : ""));
            }
            if (outcome.ExitCode is int startupExitCode && startupExitCode != 0)
            {
                throw new InvalidOperationException(string.Format(Strings.GameExitCode, startupExitCode));
            }

            RecordResult(LoadState.Passed);
            var keepOpen = LauncherSettings.Load().KeepLauncherOpen;
            IsRunning = true;
            LoadingPanel.Visibility = Visibility.Collapsed;
            StartButton.IsEnabled = keepOpen;
            StartButton.Content = keepOpen ? Strings.Restart : Strings.GameRunning;
            PageTitle.Text = Strings.Playing;
            if (!keepOpen) _window.Hide();

            var exitCode = await monitor.Completion;
            IsRunning = false;
            if (_restartRequested) return;

            if (exitCode != 0)
            {
                RecordResult(LoadState.Failed);
                if (!_window.IsVisible) _window.Show();
                ApplyLabels();
                ShowLaunchFailure(string.Format(Strings.GameExitCode, exitCode));
                return;
            }
            if (!_window.IsVisible)
            {
                Application.Current.Shutdown(exitCode);
                return;
            }

            ApplyLabels();
            RefreshAll();
        }
        catch (GameAlreadyRunningException)
        {
            LoadingPanel.Visibility = Visibility.Collapsed;
            StartHint.Text = Strings.GameAlreadyRunning;
            ShowError(Strings.RustedWarfareIsAlreadyRunningClose);
        }
        catch (OperationCanceledException) when (preparation.IsCancellationRequested)
        {
            LoadingPanel.Visibility = Visibility.Collapsed;
            StartHint.Text = Strings.LaunchCancelled;
        }
        catch (Exception failure)
        {
            _restartRequested = false;
            _session.Log("Launch failed: " + failure);
            RecordResult(LoadState.Failed);
            ShowLaunchFailure(failure.ToString());
        }
        finally
        {
            IsRunning = false;
            _logTimer.Stop();
            _preparation = null;
            _activeLaunch = null;
            _busy = false;
            PageTitle.Text = Strings.ReadyToPlay;
            StartButton.Content = Strings.LauncherStart;
            StartButton.IsEnabled = !_restartRequested && _session.HasGameExecutable;
        }
    }

    private void OnStagingProgress(StagingProgress progress)
    {
        if (!_busy)
        {
            return;
        }

        ProgressBar.Visibility = Visibility.Visible;
        ProgressBar.IsIndeterminate = false;
        ProgressBar.Value = Math.Max(ProgressBar.Value, progress.Percent);
        StageTitle.Text = progress.Stage switch
        {
            "extensions" => Strings.LoadingExtensions,
            "engine" => Strings.StartingTheGameEngine,
            "ready" => Strings.GameReady,
            _ => Strings.LauncherLoading,
        };
        PercentText.Text = ProgressBar.Value + "%";
        ProgressText.Text = progress.Message;
    }

    private void UpdateLog(string text)
    {
        if (LaunchLog.Text == text) return;
        CopyLogButton.Content = Strings.CopyAll;
        var follow = LaunchLog.VerticalOffset + LaunchLog.ViewportHeight >= LaunchLog.ExtentHeight - 2;
        var offset = LaunchLog.VerticalOffset;
        var horizontal = LaunchLog.HorizontalOffset;
        LaunchLog.Text = text;
        if (follow) LaunchLog.ScrollToEnd();
        else LaunchLog.ScrollToVerticalOffset(offset);
        LaunchLog.ScrollToHorizontalOffset(horizontal);
    }

    private void ShowLaunchFailure(string detail)
    {
        _logTimer.Stop();
        LoadingPanel.Visibility = Visibility.Visible;
        ProgressBar.Visibility = Visibility.Collapsed;
        PercentText.Text = "";
        StartHint.Text = string.Empty;
        StageTitle.Text = Strings.LaunchFailed;
        ProgressText.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        ProgressText.Text = detail.Split(['\r', '\n'], 2)[0];
        var log = _activeLaunch?.RecentLog;
        LaunchLog.Text = string.IsNullOrEmpty(log) ? detail : detail + Environment.NewLine + Environment.NewLine + log;
        LogExpander.IsExpanded = true;
        CopyLogButton.Content = Strings.CopyAll;
        LaunchLog.ScrollToHome();
    }

    private void CopyLogClick(object sender, RoutedEventArgs e)
    {
        if (LaunchLog.Text.Length == 0) return;
        try
        {
            Clipboard.SetText(LaunchLog.Text);
            CopyLogButton.Content = Strings.Copied;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            CopyLogButton.Content = Strings.RetryCopy;
        }
    }

    private bool ResolveVersions()
    {
        var archives = VersionGroup.Scan(_session.ExtensionDirectory);
        var groups = VersionGroup.FromArchives(archives,
            _session.Library.State.SelectedVersions());
        if (groups.Count == 0)
        {
            _ = _session.Library.Entries();
            if (!_session.Library.VersionSelectionRequired)
            {
                return true;
            }

            ShowError(Strings.NoInstalledArchivesCanSatisfyThe);
            return false;
        }

        var dialog = new VersionDialog(groups, _window);
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        try
        {
            foreach (var archive in dialog.SelectedArchives)
            {
                _session.Library.SelectVersion(archive);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
            return false;
        }

        _ = _session.Library.Entries();
        RefreshAll();
        return !_session.Library.VersionSelectionRequired;
    }

    private void ChooseVersionClick(object sender, RoutedEventArgs e)
    {
        _session.VersionPrompted = true;
        ResolveVersions();
    }

    private void SaveJvmClick(object sender, RoutedEventArgs e) => TrySaveJvm(notify: true);

    private bool TrySaveJvm(bool notify)
    {
        try
        {
            var settings = JvmSettings.Parse(MaxHeapBox.Text, InitialHeapBox.Text, StackBox.Text);
            settings.Save(Path.Combine(_session.DataDirectory, JvmSettings.FileName));
            if (notify)
            {
                RefreshBadges(SafeEntries(), _session.FindJavaHome());
                JvmStatus.Text = Strings.Saved;
                _session.Log("Saved JVM options.");
            }

            return true;
        }
        catch (Exception failure) when (failure is FormatException or OverflowException
            or ArgumentException)
        {
            ShowError(Strings.LauncherJvmInvalid);
            return false;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
            return false;
        }
    }

    private void OpenFolderClick(object sender, RoutedEventArgs e) =>
        Open(_session.GameDirectory);

    private void OpenLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _session.EnsureLogExists();
            Open(_session.LogPath);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
        }
    }

    private void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true,
            });
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private void ShowError(string message) =>
        FluentDialogs.ShowInfo(_window, Strings.CommonError, message, Strings.CommonClose);
}
