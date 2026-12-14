using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Setup;
using Rwml.Win.Setup.Dialogs;
using Rwml.Win.Setup.Services;
using Wpf.Ui.Controls;

namespace Rwml.Win.Setup;

public partial class SetupWindow : FluentWindow
{
    private bool _busy;
    private bool _ready;
    private bool _hasSystemJava;

    public SetupWindow()
    {
        InitializeComponent();
        ApplyLabels();
        LoadJavaState();

        var detected = GameLocator.Detect();
        if (detected is not null)
        {
            FolderBox.Text = detected;
        }

        if (GamePayloadSource.HasEmbedded())
        {
            EmbeddedRadio.IsChecked = true;
            EmbeddedHint.Text = "安装包已内置 game-lib.jar，可直接离线安装。";
        }
        else
        {
            EmbeddedRadio.Visibility = Visibility.Collapsed;
            EmbeddedHint.Visibility = Visibility.Collapsed;

            var local = Path.Combine(AppContext.BaseDirectory, GameLocator.JarName);
            if (File.Exists(local))
            {
                JarBox.Text = local;
                LocalRadio.IsChecked = true;
            }
            else
            {
                DownloadRadio.IsChecked = true;
            }
        }

        _ready = true;
        UpdatePayloadPanels();
        RefreshStatus();
    }

    private void ApplyLabels()
    {
        SubtitleText.Text = "安装 RWML 引擎、原生 Windows 启动器与 Steam 垫片。"
                            + "Steam 将直接启动本包装器，游戏会话、覆盖层与时长统计保持不变。";
        FolderTitle.Text = "游戏目录";
        BrowseButton.Content = "浏览";
        DetectButton.Content = "自动检测";
        JavaCheck.Content = "预先安装 Java 25 到游戏目录";
        JavaHint.Text = string.Empty;
        PayloadTitle.Text = "RWML 引擎来源";
        EmbeddedRadio.Content = "使用安装包内置的引擎（推荐）";
        DownloadRadio.Content = "从 GitHub-RWML官方下载最新发行版";
        TagLabel.Text = "指定标签（可选）";
        TagHint.Text = "留空使用 releases/latest";
        LocalRadio.Content = "使用本地的 game-lib.jar";
        JarBrowseButton.Content = "浏览";
        ActionHint.Text = "安装会备份原始可执行文件为 Rusted Warfare.exe.rwml-original，"
                          + "并写入 rwml-install.json 与 rwml-win.json。扩展与存档不受影响。";
        InstallButton.Content = "安装 / 更新";
        RepairButton.Content = "修复启动器";
        RestoreButton.Content = "恢复原版";
        RestoreButton.Style = (Style)FindResource("DangerButton");
        CloseButton.Content = "关闭";
        LogTitle.Text = "安装日志";
        if (LogBox.Text.Length == 0)
        {
            Append("准备就绪。");
        }
    }

    /// <summary>
    /// Detects an existing Java 25 runtime. When the system already provides one, the optional
    /// provisioning step is disabled so setup never downloads a second copy.
    /// </summary>
    private void LoadJavaState()
    {
        var systemHome = JavaRuntime.BestSystemHome();
        if (systemHome is not null)
        {
            _hasSystemJava = true;
            var version = JavaRuntime.VersionOf(systemHome);
            JavaCheck.IsChecked = false;
            JavaCheck.IsEnabled = false;
            JavaCheck.Content = "已检测到系统 Java " + version + "，安装后直接使用";
            JavaHint.Text = systemHome;
            Append("已检测到系统 Java " + version + "：" + systemHome + "（无需预装）");
        }
        else
        {
            _hasSystemJava = false;
            JavaCheck.IsChecked = false;
            JavaCheck.Content = "未检测到 Java 25，可勾选预装到游戏目录";
            JavaHint.Text = "系统未安装 Java 25。勾选后安装时会下载并预装；不勾选则首次启动游戏时自动下载。";
            Append("未检测到系统 Java 25，建议预先安装或让游戏首次启动时自动下载。");
        }
    }

    private void PayloadChanged(object sender, RoutedEventArgs e)
    {
        if (_ready)
        {
            UpdatePayloadPanels();
        }
    }

    private void UpdatePayloadPanels()
    {
        var download = DownloadRadio.IsChecked == true;
        var local = LocalRadio.IsChecked == true;
        DownloadPanel.IsEnabled = !_busy && download;
        LocalPanel.IsEnabled = !_busy && local;
        TagBox.IsEnabled = !_busy && download;
        JarBox.IsEnabled = !_busy && local;
        JarBrowseButton.IsEnabled = !_busy && local;
    }

    private void RefreshStatus()
    {
        if (_busy)
        {
            return;
        }

        var folder = FolderBox.Text.Trim();
        if (folder.Length == 0 || !GameLocator.IsGameDirectory(folder))
        {
            StatusText.Text = folder.Length == 0
                ? "请选择 Rusted Warfare 游戏目录。"
                : "该目录中缺少 game-lib.jar 或 Rusted Warfare.exe。";
            return;
        }

        try
        {
            var status = SetupService.Inspect(folder);
            StatusText.Text = SetupCommand.Describe(status)
                              + " · 启动器 " + AppInfo.SoftwareVersion
                              + (string.IsNullOrEmpty(status.InstalledVersion)
                                  ? string.Empty
                                  : " · 引擎 " + status.InstalledVersion);
        }
        catch (Exception failure)
        {
            StatusText.Text = failure.Message;
        }
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择 Rusted Warfare 游戏目录",
            Multiselect = false,
            InitialDirectory = Directory.Exists(FolderBox.Text) ? FolderBox.Text : string.Empty,
        };
        if (dialog.ShowDialog(this) == true)
        {
            FolderBox.Text = dialog.FolderName;
            RefreshStatus();
        }
    }

    private void DetectClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var detected = GameLocator.Detect();
        if (detected is null)
        {
            Append("未能自动定位游戏目录，请手动选择。");
            FluentDialogs.ShowInfo(this, "RWML", "未找到 Rusted Warfare，请使用“浏览”选择游戏目录。", "确定");
            return;
        }

        FolderBox.Text = detected;
        Append("已检测到游戏目录：" + detected);
        RefreshStatus();
    }

    private void JarBrowseClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 game-lib.jar",
            Filter = "RWML 引擎 (game-lib.jar)|game-lib.jar|Java 归档 (*.jar)|*.jar",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true)
        {
            JarBox.Text = dialog.FileName;
        }
    }

    private async void InstallClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var request = await ResolveInstallAsync();
        if (request is null)
        {
            return;
        }

        var options = request.Options;
        var directory = request.Directory;
        var mode = LocalRadio.IsChecked == true
            ? "本地 game-lib.jar：\n" + JarBox.Text.Trim()
            : "GitHub 官方发行版" + (string.IsNullOrWhiteSpace(TagBox.Text)
                ? "（最新）"
                : "（" + TagBox.Text.Trim() + "）");
        if (!await ConfirmAsync("开始安装？",
                "将安装到：\n" + directory + "\n\n引擎来源：\n" + mode
                + "\n\n原版可执行文件会备份为 " + SetupService.EntryBackupName
                + "，Steam 随后直接启动 RWML 启动器。",
                "安装"))
        {
            return;
        }

        var installed = await RunAsync("安装", async () =>
        {
            var progress = new Progress<SetupProgress>(Report);
            var outcome = await SetupCommand.InstallAsync(options, directory, progress, Append);
            Append("完成：启动器 " + outcome.LauncherVersion
                   + "，引擎 " + outcome.Engine.Version
                   + (outcome.Engine.OriginalBackedUp ? "（已保留原版备份）" : string.Empty) + "。");
        });
        if (installed)
        {
            FluentDialogs.ShowInfo(this, "RWML", "安装完成。\n\nSteam 将通过 RWML 启动器直接进入游戏；"
                                                   + "双击游戏目录中的 Rusted Warfare.exe 可打开启动器界面，"
                                                   + "管理扩展与启动选项。", "确定");
        }
    }

    private async void RepairClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var directory = await ResolveDirectoryAsync();
        if (directory is null)
        {
            return;
        }

        if (!await ConfirmAsync("修复启动器？",
                "将重新写入 RWML 启动器入口并清理旧的 rwml-win 目录，不会改动 game-lib.jar、扩展或存档。",
                "修复"))
        {
            return;
        }

        var repaired = await RunAsync("修复", () => Task.Run(() =>
        {
            SetupCommand.Repair(directory, Append);
        }));
        if (repaired)
        {
            FluentDialogs.ShowInfo(this, "RWML", "启动器入口已修复。", "确定");
        }
    }

    private async void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var directory = await ResolveDirectoryAsync();
        if (directory is null)
        {
            return;
        }

        if (!await ConfirmAsync("恢复原版游戏？",
                "将从 game-lib.jar.original 与 " + SetupService.EntryBackupName
                + " 恢复文件，并删除可选 Java 运行时。\n\n"
                + "扩展、存档和语言设置会保留。",
                "恢复", danger: true))
        {
            return;
        }

        var complete = true;
        var restored = await RunAsync("恢复", () => Task.Run(() =>
        {
            complete = SetupCommand.Restore(directory, Append);
        }));
        if (restored)
        {
            FluentDialogs.ShowInfo(this, "RWML", complete
                    ? "已恢复原版 Rusted Warfare。"
                    : "启动器已移除，但未找到原版可执行文件备份；Steam 仍指向 RWML 启动器。\n\n"
                      + "请在 Steam 中验证游戏文件完整性以恢复 Rusted Warfare.exe。", "确定");
        }
    }

    private sealed record InstallRequest(SetupOptions Options, string Directory);

    private async Task<InstallRequest?> ResolveInstallAsync()
    {
        var options = BuildOptions();
        string directory;
        try
        {
            directory = SetupCommand.ResolveDirectory(FolderBox.Text.Trim());
        }
        catch (SetupLocationException failure)
        {
            await FluentDialogs.ShowInfoAsync(this, "RWML", failure.Message, "确定");
            return null;
        }

        if (LocalRadio.IsChecked == true)
        {
            var jar = JarBox.Text.Trim();
            if (jar.Length == 0 || !File.Exists(jar))
            {
                await FluentDialogs.ShowInfoAsync(this, "RWML", "请选择存在的 game-lib.jar。", "确定");
                return null;
            }
        }

        if (!SetupService.HasPayload())
        {
            await FluentDialogs.ShowInfoAsync(this, "RWML",
                "此安装程序缺少启动器载荷，请使用官方发布的安装包，或重新构建安装器。", "确定");
            return null;
        }

        return new InstallRequest(options, directory);
    }

    private async Task<string?> ResolveDirectoryAsync()
    {
        try
        {
            return SetupCommand.ResolveDirectory(FolderBox.Text.Trim());
        }
        catch (SetupLocationException failure)
        {
            await FluentDialogs.ShowInfoAsync(this, "RWML", failure.Message, "确定");
            return null;
        }
    }

    private SetupOptions BuildOptions()
    {
        var payload = EmbeddedRadio.IsChecked == true
            ? PayloadMode.Embedded
            : LocalRadio.IsChecked == true ? PayloadMode.Local : PayloadMode.Download;
        return new SetupOptions(
            SetupMode.Install,
            FolderBox.Text.Trim(),
            payload,
            JarBox.Text.Trim(),
            TagBox.Text.Trim(),
            JavaCheck.IsChecked == true);
    }

    private async Task<bool> RunAsync(string action, Func<Task> work)
    {
        _busy = true;
        SetBusy(true);
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        ProgressText.Visibility = Visibility.Visible;
        ProgressText.Text = "正在" + action + "…";
        Append("开始" + action + "。");
        try
        {
            await work();
            Append(action + "完成。");
            ProgressText.Text = action + "完成。";
            return true;
        }
        catch (Exception failure)
        {
            Append("失败：" + failure.Message);
            ProgressText.Text = failure.Message;
            FluentDialogs.ShowInfo(this, "RWML", failure.Message, "确定");
            return false;
        }
        finally
        {
            _busy = false;
            SetBusy(false);
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Collapsed;
            RefreshStatus();
        }
    }

    private void SetBusy(bool busy)
    {
        InstallButton.IsEnabled = !busy;
        RepairButton.IsEnabled = !busy;
        RestoreButton.IsEnabled = !busy;
        BrowseButton.IsEnabled = !busy;
        DetectButton.IsEnabled = !busy;
        FolderBox.IsEnabled = !busy;
        JavaCheck.IsEnabled = !busy && !_hasSystemJava;
        DownloadRadio.IsEnabled = !busy;
        LocalRadio.IsEnabled = !busy;
        EmbeddedRadio.IsEnabled = !busy;
        UpdatePayloadPanels();
    }

    private void Report(SetupProgress progress)
    {
        if (progress.Percent is { } percent)
        {
            Progress.IsIndeterminate = false;
            Progress.Value = percent;
        }
        else
        {
            Progress.IsIndeterminate = true;
        }

        ProgressText.Text = progress.Stage;
    }

    private void Append(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => Append(message));
            return;
        }

        LogBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message
                          + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    private Task<bool> ConfirmAsync(string title, string message, string confirm, bool danger = false) =>
        FluentDialogs.ConfirmAsync(this, title, message, confirm, "取消", danger);

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        if (!_busy)
        {
            Close();
        }
    }
}
