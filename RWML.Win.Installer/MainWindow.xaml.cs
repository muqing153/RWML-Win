using System.Windows;
using System.Windows.Media;
using Rwml.Win.Installer.Dialogs;
using Rwml.Win.Installer.Pages;
using Rwml.Win.Installer.Services;
using Wpf.Ui.Controls;

namespace Rwml.Win.Installer;

public partial class MainWindow : FluentWindow
{
    private enum WizardStep { Welcome, Options, Installing, Finished }

    private enum WizardMode { Install, Update, Uninstall }

    private readonly WizardMode _mode;
    private readonly WelcomePage _welcomePage = new();
    private readonly OptionsPage _optionsPage = new();
    private readonly ProgressPage _progressPage = new();
    private readonly FinishPage _finishPage = new();
    private readonly IProgress<InstallProgress> _progress;
    private CancellationTokenSource? _installCancellation;
    private WizardStep _step;

    internal MainWindow(InstallerOptions options)
    {
        InitializeComponent();
        _mode = options.Uninstall ? WizardMode.Uninstall
             : InstallService.IsInstalled() ? WizardMode.Update
             : WizardMode.Install;
        _progress = new Progress<InstallProgress>(ReportProgress);

        switch (_mode)
        {
            case WizardMode.Uninstall:
                _welcomePage.ConfigureUninstall();
                _finishPage.ConfigureUninstall();
                Dot1.Visibility = Visibility.Collapsed;
                break;
            case WizardMode.Update:
                _welcomePage.ConfigureUpdate(
                    InstallService.GetInstalledVersion() ?? "未知",
                    InstallService.Version);
                _finishPage.ConfigureUpdate(InstallService.Version);
                Dot1.Visibility = Visibility.Collapsed;
                break;
            default:
                _welcomePage.ConfigureInstall();
                _finishPage.ConfigureInstall();
                break;
        }

        ShowStep(WizardStep.Welcome);
    }

    private void ShowStep(WizardStep step)
    {
        _step = step;
        PageHost.Content = step switch
        {
            WizardStep.Welcome => _welcomePage,
            WizardStep.Options => _optionsPage,
            WizardStep.Installing => _progressPage,
            WizardStep.Finished => _finishPage,
            _ => _welcomePage,
        };

        PrimaryButton.Content = (_mode, step) switch
        {
            (WizardMode.Uninstall, WizardStep.Welcome) => "卸载",
            (WizardMode.Update, WizardStep.Welcome) => "更新",
            (_, WizardStep.Welcome) => "下一步",
            (_, WizardStep.Options) => "安装",
            (WizardMode.Uninstall, WizardStep.Installing) => "正在卸载",
            (WizardMode.Update, WizardStep.Installing) => "正在更新",
            (_, WizardStep.Installing) => "正在安装",
            (_, WizardStep.Finished) => "完成",
            _ => "下一步",
        };
        PrimaryButton.IsEnabled = step != WizardStep.Installing;

        BackLink.Visibility = step switch
        {
            WizardStep.Options when _mode == WizardMode.Install => Visibility.Visible,
            WizardStep.Welcome when _mode == WizardMode.Update => Visibility.Visible,
            _ => Visibility.Collapsed,
        };
        BackLink.Content = _mode == WizardMode.Update ? "暂不更新" : "上一步";

        UpdateDots(step);
    }

    private void UpdateDots(WizardStep step)
    {
        var activeIndex = _mode == WizardMode.Install
            ? (int)step
            : step switch
            {
                WizardStep.Welcome => 0,
                WizardStep.Installing => 2,
                WizardStep.Finished => 3,
                _ => 0,
            };
        var dots = new[] { Dot0, Dot1, Dot2, Dot3 };
        for (var i = 0; i < dots.Length; i++)
        {
            var on = i == activeIndex;
            dots[i].Fill = on
                ? (SolidColorBrush)FindResource("AccentFillColorDefaultBrush")
                : new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8));
        }
    }

    private void ReportProgress(InstallProgress value)
    {
        _progressPage.SetState(value.Percent, value.Task);
        if (value.Detail is { Length: > 0 })
            _progressPage.AppendDetail(value.Detail);
    }

    private async void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        switch (_step)
        {
            case WizardStep.Welcome when _mode == WizardMode.Uninstall:
                await RunUninstallAsync();
                break;
            case WizardStep.Welcome when _mode == WizardMode.Update:
                await RunUpdateAsync();
                break;
            case WizardStep.Welcome:
                ShowStep(WizardStep.Options);
                break;
            case WizardStep.Options:
                await RunInstallAsync();
                break;
            case WizardStep.Finished:
                if (_mode != WizardMode.Uninstall && _finishPage.RunAfterFinish)
                    StartLauncher();
                Close();
                break;
        }
    }

    private void BackLink_Click(object sender, RoutedEventArgs e)
    {
        if (_step == WizardStep.Options && _mode == WizardMode.Install)
            ShowStep(WizardStep.Welcome);
        else if (_step == WizardStep.Welcome && _mode == WizardMode.Update)
            Close();
    }

    private async void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step == WizardStep.Installing)
        {
            _installCancellation?.Cancel();
            return;
        }

        Close();
    }

    private async Task RunInstallAsync()
    {
        var install = _optionsPage.CollectInstallOptions();
        if (install is null)
        {
            await InstallerDialogs.ShowInfoAsync(this, "安装路径无效", "请输入有效的安装路径。", "确定");
            return;
        }

        if (InstallService.IsLauncherRunning())
        {
            await InstallerDialogs.ShowInfoAsync(this, "RWML-Win 正在运行", "请先关闭启动器，然后继续安装。", "确定");
            return;
        }

        ShowStep(WizardStep.Installing);
        _progressPage.Reset("正在安装", "RWML-Win 正在安装，请稍候。");
        _installCancellation = new CancellationTokenSource();
        try
        {
            await InstallService.InstallAsync(install, _progress, _installCancellation.Token);
            ShowStep(WizardStep.Finished);
        }
        catch (OperationCanceledException)
        {
            ShowStep(WizardStep.Options);
        }
        catch (Exception ex)
        {
            await InstallerDialogs.ShowInfoAsync(this, "安装失败", ex.Message, "确定");
            ShowStep(WizardStep.Options);
        }
    }

    private async Task RunUpdateAsync()
    {
        if (InstallService.IsLauncherRunning())
        {
            await InstallerDialogs.ShowInfoAsync(this, "RWML-Win 正在运行", "请先关闭启动器，然后继续更新。", "确定");
            return;
        }

        // 更新到原安装路径，快捷方式按现有配置保留。
        var install = new InstallOptions(
            InstallService.GetDefaultInstallDirectory(),
            InstallService.DesktopShortcutExists(),
            InstallService.StartMenuShortcutExists());

        ShowStep(WizardStep.Installing);
        _progressPage.Reset("正在更新", "RWML-Win 正在更新，请稍候。");
        _installCancellation = new CancellationTokenSource();
        try
        {
            await InstallService.InstallAsync(install, _progress, _installCancellation.Token);
            ShowStep(WizardStep.Finished);
        }
        catch (OperationCanceledException)
        {
            ShowStep(WizardStep.Welcome);
        }
        catch (Exception ex)
        {
            await InstallerDialogs.ShowInfoAsync(this, "更新失败", ex.Message, "确定");
            ShowStep(WizardStep.Welcome);
        }
    }

    private async Task RunUninstallAsync()
    {
        var confirmed = await InstallerDialogs.ConfirmAsync(
            this,
            "卸载 RWML-Win",
            "将删除安装目录、快捷方式与注册表项，该操作无法撤销。",
            "卸载",
            "取消",
            danger: true);
        if (!confirmed)
            return;

        ShowStep(WizardStep.Installing);
        _progressPage.Reset("正在卸载", "RWML-Win 正在卸载，请稍候。");
        try
        {
            await InstallService.UninstallAsync(_progress, CancellationToken.None);
            ShowStep(WizardStep.Finished);
        }
        catch (Exception ex)
        {
            await InstallerDialogs.ShowInfoAsync(this, "卸载失败", ex.Message, "确定");
            ShowStep(WizardStep.Welcome);
        }
    }

    private void StartLauncher()
    {
        var directory = InstallService.GetRegisteredInstallLocation();
        if (string.IsNullOrWhiteSpace(directory))
            return;
        var launcher = System.IO.Path.Combine(directory, "RWML.Launcher.exe");
        if (System.IO.File.Exists(launcher))
            System.Diagnostics.Process.Start(launcher);
    }
}