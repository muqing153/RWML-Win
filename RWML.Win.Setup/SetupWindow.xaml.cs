using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Setup;
using Rwml.Win.Setup.Dialogs;
using Rwml.Win.Setup.Services;
using Wpf.Ui.Controls;

namespace Rwml.Win.Setup;

public partial class SetupWindow : FluentWindow
{
    private bool _ready;
    private bool _busy;
    private bool _checkingJava = true;
    private bool _hasSystemJava;

    public SetupWindow()
    {
        InitializeComponent();
        FolderBox.Text = GameLocator.Detect() ?? string.Empty;

        var hasEngine = GamePayloadSource.HasEmbedded();
        EmbeddedRadio.Visibility = hasEngine ? Visibility.Visible : Visibility.Collapsed;
        var localJar = Path.Combine(AppContext.BaseDirectory, GameLocator.JarName);
        if (hasEngine)
        {
            EmbeddedRadio.IsChecked = true;
        }
        else if (File.Exists(localJar))
        {
            JarBox.Text = localJar;
            LocalRadio.IsChecked = true;
        }
        else
        {
            DownloadRadio.IsChecked = true;
        }

        _ready = true;
        RefreshControls();
        Loaded += DetectJavaOnLoad;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_busy) e.Cancel = true;
    }

    private async void DetectJavaOnLoad(object sender, RoutedEventArgs e)
    {
        Loaded -= DetectJavaOnLoad;
        try
        {
            var java = await Task.Run(() => JavaRuntime.BestSystemHome());
            _hasSystemJava = java is not null;
            if (java is not null) Append("检测到 Java " + JavaRuntime.VersionOf(java) + " · " + java);
        }
        catch (Exception failure)
        {
            Append("Java 检测失败 · " + failure.Message);
        }
        finally
        {
            _checkingJava = false;
            RefreshControls();
        }
    }

    private bool LauncherOnly => LauncherOnlyRadio.IsChecked == true;

    private void FolderChanged(object sender, TextChangedEventArgs e) => RefreshControls();

    private void OptionChanged(object sender, RoutedEventArgs e) => RefreshControls();

    private void RefreshControls()
    {
        if (!_ready) return;

        var folder = FolderBox.Text.Trim().Trim('"');
        var valid = GameLocator.IsGameDirectory(folder);
        var installed = valid && SetupService.HasEntry(folder);

        StatusText.Text = folder.Length == 0 ? string.Empty
            : !valid ? "请选择 Rusted Warfare 游戏目录。"
            : installed ? "已安装启动器"
            : string.Empty;
        EngineCard.Visibility = LauncherOnly ? Visibility.Collapsed : Visibility.Visible;
        TagBox.Visibility = DownloadRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LocalPanel.Visibility = LocalRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        JavaCheck.Visibility = _hasSystemJava || _checkingJava ? Visibility.Collapsed : Visibility.Visible;
        InstallButton.Content = LauncherOnly
            ? installed ? "更新启动器" : "安装启动器"
            : "安装 / 更新";

        FolderBox.IsEnabled = BrowseButton.IsEnabled = DetectButton.IsEnabled = !_busy;
        ModePanel.IsEnabled = EngineCard.IsEnabled = CloseButton.IsEnabled = !_busy;
        InstallButton.IsEnabled = !_busy && valid;
        RestoreButton.IsEnabled = !_busy && valid;
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择 Rusted Warfare 游戏目录",
            InitialDirectory = Directory.Exists(FolderBox.Text) ? FolderBox.Text : string.Empty,
        };
        if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName;
    }

    private void DetectClick(object sender, RoutedEventArgs e)
    {
        if (GameLocator.Detect() is { } folder)
        {
            FolderBox.Text = folder;
            Append("已检测到游戏目录 · " + folder);
        }
        else
        {
            StatusText.Text = "未找到游戏，请手动浏览。";
        }
    }

    private void JarBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 game-lib.jar",
            Filter = "JAR 文件 (*.jar)|*.jar",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true) JarBox.Text = dialog.FileName;
    }

    private async void InstallClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var directory = ResolveDirectory();
        if (directory is null) return;

        if (!SetupService.HasPayload())
        {
            ProgressText.Text = "安装包缺少启动器载荷。";
            return;
        }

        var launcherOnly = LauncherOnly;
        var action = launcherOnly ? (string)InstallButton.Content : "安装";
        var options = launcherOnly ? null : BuildOptions(directory);
        if (options?.Payload == PayloadMode.Local && !File.Exists(options.Jar))
        {
            ProgressText.Text = "请选择存在的 game-lib.jar。";
            JarBox.Focus();
            return;
        }

        var detail = options?.Payload switch
        {
            null => "保留现有引擎和 Java 运行时。",
            PayloadMode.Embedded => "引擎 · 安装包内置",
            PayloadMode.Local => "引擎 · " + options.Jar,
            _ => "引擎 · GitHub " + (string.IsNullOrEmpty(options?.Tag) ? "最新发行版" : options.Tag),
        };
        if (!await ConfirmAsync($"确认{action}？", directory + "\n\n" + detail, action)) return;

        await RunAsync(action, async () =>
        {
            if (options is null)
            {
                var outcome = await Task.Run(() => SetupService.InstallLauncher(directory, log: Append));
                Append("启动器版本 · " + outcome.LauncherVersion);
                return action + "完成。";
            }

            var installed = await SetupCommand.InstallAsync(options, directory,
                new Progress<SetupProgress>(Report), Append);
            Append("启动器 " + installed.LauncherVersion + " · 引擎 " + installed.Engine.Version);
            return "安装完成。";
        });
    }

    private async void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var directory = ResolveDirectory();
        if (directory is null) return;

        if (!await ConfirmAsync("恢复原版游戏？",
                directory + "\n\n将恢复原版引擎和游戏入口，并移除预装的 Java。扩展和存档会保留。",
                "恢复", danger: true)) return;

        await RunAsync("恢复", async () =>
        {
            var complete = await Task.Run(() => SetupCommand.Restore(directory, Append));
            return complete ? "已恢复原版游戏。" : "原版入口备份缺失，请在 Steam 中验证游戏文件。";
        });
    }

    private string? ResolveDirectory()
    {
        try
        {
            return SetupCommand.ResolveDirectory(FolderBox.Text.Trim());
        }
        catch (SetupLocationException failure)
        {
            ProgressText.Text = failure.Message;
            return null;
        }
    }

    private SetupOptions BuildOptions(string directory)
    {
        var payload = EmbeddedRadio.IsChecked == true ? PayloadMode.Embedded
            : LocalRadio.IsChecked == true ? PayloadMode.Local
            : PayloadMode.Download;
        return new SetupOptions(SetupMode.Install, directory, payload,
            JarBox.Text.Trim(), TagBox.Text.Trim(), !_hasSystemJava && JavaCheck.IsChecked == true);
    }

    private async Task RunAsync(string action, Func<Task<string>> work)
    {
        _busy = true;
        RefreshControls();
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        ProgressText.Text = "正在" + action + "…";
        Append(ProgressText.Text);
        try
        {
            ProgressText.Text = await work();
            Append(ProgressText.Text);
        }
        catch (Exception failure)
        {
            ProgressText.Text = failure.Message;
            Append(failure.ToString());
            LogExpander.IsExpanded = true;
        }
        finally
        {
            _busy = false;
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Collapsed;
            RefreshControls();
        }
    }

    private void Report(SetupProgress progress)
    {
        if (!_busy) return;
        Progress.IsIndeterminate = progress.Percent is null;
        if (progress.Percent is { } percent) Progress.Value = percent;
        ProgressText.Text = progress.Stage;
    }

    private void Append(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => Append(message));
            return;
        }

        LogBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    private Task<bool> ConfirmAsync(string title, string message, string confirm, bool danger = false) =>
        FluentDialogs.ConfirmAsync(this, title, message, confirm, "取消", danger);

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
}
