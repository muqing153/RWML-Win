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
    private readonly UiText _text;
    private bool _busy;
    private bool _loaded;

    public LaunchPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        _text = session.Text;
        InitializeComponent();
        ApplyLabels();
        LoadJvm();
        RefreshAll();
        Loaded += OnLoaded;
    }

    private void ApplyLabels()
    {
        PageTitle.Text = _text.T("Ready to play", "准备开始");
        PageSubtitle.Text = _text.M("launcher.subtitle");
        StartButton.Content = _text.M("launcher.start");
        ChooseVersionButton.Content = _text.M("extensions.chooseVersion");
        JvmTitle.Text = _text.M("launcher.jvmOptions");
        JvmHint.Text = _text.M("launcher.jvmHint");
        MaxHeapLabel.Text = _text.M("launcher.jvmMaxHeap");
        InitialHeapLabel.Text = _text.M("launcher.jvmInitialHeap");
        StackLabel.Text = _text.M("launcher.jvmThreadStack");
        SaveJvmButton.Content = _text.M("launcher.jvmSave");
        PathsTitle.Text = _text.T("Installation", "安装位置");
        OpenFolderButton.Content = _text.T("Open game folder", "打开游戏目录");
        OpenLogButton.Content = _text.T("Open log", "查看日志");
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
        var feature = JavaRuntime.VersionOf(java);
        var entries = SafeEntries();
        var enabled = entries.Count(entry => entry.Valid && entry.Enabled);
        var disabled = entries.Count(entry => entry.Valid && !entry.Enabled);
        var broken = entries.Count(entry => !entry.Valid);

        BadgePanel.Children.Clear();
        AddBadge(_text.T("Game files verified", "游戏文件已验证"),
            _session.HasGameExecutable ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush");
        AddBadge(java is not null
                ? "Java " + feature
                : _text.T("Java 25 missing", "Java 25 未安装"),
            java is not null ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
        AddBadge(_text.T(enabled + " enabled", enabled + " 个已启用"), null);
        if (disabled > 0 || broken > 0)
        {
            AddBadge(_text.T(disabled + " disabled",
                    disabled + " 个已禁用") + (broken > 0
                    ? " · " + broken + _text.T(" failed", " 个失败")
                    : string.Empty),
                broken > 0 ? "SystemFillColorCautionBrush" : null);
        }

        AddBadge(_session.IsEntryInstalled()
                ? _text.T("Steam entry installed", "Steam 入口已接管")
                : _text.T("Launcher is not the game entry", "启动器未接管游戏入口"),
            _session.IsEntryInstalled() ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");

        var engine = string.IsNullOrEmpty(_session.InstalledVersion)
            ? (GameInstaller.IsRwmlJar(_session.GameJar)
                ? JarVersion.ReadOrUnknown(_session.GameJar)
                : _text.T("original files", "原版文件"))
            : _session.InstalledVersion;
        GameMeta.Text = _text.T("RWML engine " + engine + " · Windows launcher " + _session.WrapperVersion,
            "RWML 引擎 " + engine + " · Windows 启动器 " + _session.WrapperVersion);

        GamePathText.Text = _text.T("Game: ", "游戏目录：") + _session.GameDirectory;
        JavaPathText.Text = java is not null
            ? _text.T("Java: ", "Java：") + java
            : _text.T("Java: not found yet; the first game launch downloads a runtime.",
                "Java：尚未找到，首次启动游戏时会自动下载运行时。");

        var pending = _session.Library.VersionSelectionRequired;
        var changed = _session.Library.RestartRequired;
        if (pending)
        {
            NoticeBorder.Visibility = Visibility.Visible;
            NoticeText.Text = _text.M("extensions.chooseVersionRequired");
            ChooseVersionButton.Visibility = Visibility.Visible;
            StartHint.Text = _text.M("extensions.chooseVersionRequired");
        }
        else if (changed)
        {
            NoticeBorder.Visibility = Visibility.Visible;
            NoticeText.Text = _text.T(
                "Extension changes are saved. The next game process loads them.",
                "扩展变更已保存，下次游戏进程启动时生效。");
            ChooseVersionButton.Visibility = Visibility.Collapsed;
            StartHint.Text = _text.M("launcher.ready");
        }
        else
        {
            NoticeBorder.Visibility = Visibility.Collapsed;
            StartHint.Text = java is not null
                ? _text.M("launcher.ready")
                : _text.T("Java 25 will be prepared on first launch.",
                    "首次启动时将准备 Java 25。");
        }

        if (!_session.HasGameExecutable)
        {
            StartHint.Text = _text.T("Rusted Warfare - 64.exe is missing. Verify the game files.",
                "缺少 Rusted Warfare - 64.exe，请在 Steam 中验证游戏文件。");
        }

        StartButton.IsEnabled = !_busy && _session.HasGameExecutable;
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

    private void AddBadge(string label, string? brushKey)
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

        BadgePanel.Children.Add(new Border
        {
            Style = (Style)FindResource("Pill"),
            Child = content,
        });
    }

    private async void StartClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        if (!TrySaveJvm(notify: false))
        {
            return;
        }

        if (_session.Library.VersionSelectionRequired && !ResolveVersions())
        {
            RefreshAll();
            return;
        }

        if (!_session.HasGameExecutable)
        {
            ShowError(_text.T("Rusted Warfare - 64.exe was not found. Verify the game files in Steam.",
                "找不到 Rusted Warfare - 64.exe，请在 Steam 中验证游戏文件。"));
            return;
        }


        _busy = true;
        StartButton.IsEnabled = false;
        ProgressBar.Visibility = Visibility.Visible;
        ProgressBar.IsIndeterminate = true;
        ProgressText.Visibility = Visibility.Visible;
        ProgressText.Text = _text.M("launcher.loading");
        StartHint.Text = _text.M("launcher.loading");

        GameProcessJob? job = null;
        try
        {
            job = GameProcessJob.Create(_session.Log);
            var monitor = LaunchService.StartGame(_session.GameDirectory,
                _session.ForwardedArguments, _session.Log);
            job?.Assign(monitor.Process, _session.Log);
            _session.Log("Game started. PID " + monitor.Process.Id);

            monitor.ProgressChanged += progress =>
                Dispatcher.BeginInvoke(() => OnStagingProgress(progress));
            monitor.LineRead += line =>
            {
                if (line.StartsWith("[rwml]", StringComparison.Ordinal)
                    || line.StartsWith("[builtin]", StringComparison.Ordinal))
                {
                    _session.Log(line);
                }
            };

            var outcome = await monitor.WaitForStagingAsync();
            if (outcome.Problems.Count > 0)
            {
                // Keep the launcher open so the failure is readable. Shutting down as soon as the
                // game exits made the window flash and close, which looked like a crash.
                ShowStagingProblems(outcome);
                StartButton.IsEnabled = _session.HasGameExecutable;
                StartHint.Text = _text.M("launcher.failed");
                _busy = false;
                _ = monitor.Completion.ContinueWith(_ =>
                {
                    monitor.Dispose();
                    job?.Dispose();
                }, TaskScheduler.Default);
                return;
            }

            if (outcome.Exited && !outcome.Completed)
            {
                _busy = false;
                ProgressBar.Visibility = Visibility.Collapsed;
                ProgressText.Visibility = Visibility.Visible;
                ProgressText.Text = _text.T(
                    "The game exited before extensions finished loading.",
                    "游戏在扩展加载完成前退出。")
                    + (outcome.ExitCode is int code ? " (" + code + ")" : string.Empty);
                StartButton.IsEnabled = _session.HasGameExecutable;
                StartHint.Text = _text.M("launcher.failed");
                ShowError(ProgressText.Text);
                return;
            }

            if (outcome.TimedOut)
            {
                // RWML is still staging or instantiating; keep the window visible rather than
                // pretending the game is ready.
                ProgressBar.IsIndeterminate = true;
                ProgressText.Text = _text.T("Still loading extensions…", "仍在加载扩展…");
                StartButton.IsEnabled = false;
                _busy = false;
                var lateCode = await monitor.Completion;
                monitor.Dispose();
                job?.Dispose();
                Application.Current.Shutdown(lateCode);
                return;
            }

            // Extensions loaded. Hide the launcher, but keep this process alive and draining the
            // redirected console pipe until the game exits; closing it earlier would break the
            // game's stdout writes.
            _window.Hide();
            var exitCode = await monitor.Completion;
            monitor.Dispose();
            job?.Dispose();
            Application.Current.Shutdown(exitCode);
        }
        catch (Exception failure)
        {
            job?.Dispose();
            _session.Log("Launch failed: " + failure);
            _busy = false;
            ProgressBar.Visibility = Visibility.Collapsed;
            ProgressText.Visibility = Visibility.Collapsed;
            StartHint.Text = _text.M("launcher.failed");
            StartButton.IsEnabled = _session.HasGameExecutable;
            ShowError(failure.Message);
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
        ProgressText.Visibility = Visibility.Visible;
        ProgressText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        ProgressText.Text = progress.Percent + "%  " + progress.Message;
        StartHint.Text = progress.Percent + "%";
    }

    private void ShowStagingProblems(StagingOutcome outcome)
    {
        var specific = outcome.Problems
            .Where(problem => !IsGenericFailure(problem))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (specific.Length == 0)
        {
            specific = outcome.Problems.Distinct(StringComparer.Ordinal).ToArray();
        }

        ProgressBar.Visibility = Visibility.Collapsed;
        ProgressText.Visibility = Visibility.Visible;
        ProgressText.SetResourceReference(TextBlock.ForegroundProperty,
            "SystemFillColorCriticalBrush");
        ProgressText.Text = _text.T("Extension loading failed:", "扩展加载失败：")
            + Environment.NewLine
            + string.Join(Environment.NewLine, specific.Select(problem => "· " + problem));
    }

    private static bool IsGenericFailure(string problem) =>
        problem.StartsWith("The RWML launcher failed.", StringComparison.OrdinalIgnoreCase)
        || problem.StartsWith("The RWML launcher could not prepare", StringComparison.OrdinalIgnoreCase);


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

            ShowError(_text.T("No installed archives can satisfy the recorded version selection.",
                "已安装的扩展档案无法满足当前版本选择。"));
            return false;
        }

        var dialog = new VersionDialog(groups, _text, _window);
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
                JvmStatus.Text = _text.T("Saved", "已保存");
                _session.Log("Saved JVM options.");
            }

            return true;
        }
        catch (Exception failure) when (failure is FormatException or OverflowException
            or ArgumentException)
        {
            ShowError(_text.M("launcher.jvmInvalid"));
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
        if (!File.Exists(_session.LogPath))
        {
            File.WriteAllText(_session.LogPath, string.Empty);
        }

        Open(_session.LogPath);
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
        FluentDialogs.ShowInfo(_window, _text.M("common.error"), message, _text.M("common.close"));
}
