using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Installer.Services;

namespace Rwml.Win.Installer.Pages;

public partial class WelcomePage : UserControl
{
    private const string ReleasesUrl = "https://github.com/muqing153/RWML-Win/releases";

    public WelcomePage()
    {
        InitializeComponent();
        VersionText.Text = $"版本 {InstallService.Version} · x64";
    }

    public void ConfigureInstall()
    {
        DescriptionText.Text =
            "RWML-Win 是《铁锈战争》的 Windows 图形启动器，用于集中管理多个游戏安装、" +
            "安装 RWML 引擎并管理扩展。本向导将引导你完成安装。";
    }

    public void ConfigureUpdate(string installedVersion, string newVersion)
    {
        VersionText.Visibility = Visibility.Collapsed;
        UpdateVersionPanel.Visibility = Visibility.Visible;
        OldVersionText.Text = "当前 " + installedVersion;
        NewVersionText.Text = "最新 " + newVersion;
        DescriptionText.Text =
            "检测到本机已安装 RWML-Win，本向导将更新到最新版本。\n安装期间请关闭启动器。";
        ReleaseNotesLink.Visibility = Visibility.Visible;
    }

    public void ConfigureUninstall()
    {
        DescriptionText.Text =
            "本向导将从本机移除 RWML-Win，包括安装目录、快捷方式与注册表项。";
    }

    private void ReleaseNotesLink_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(ReleasesUrl) { UseShellExecute = true });
}