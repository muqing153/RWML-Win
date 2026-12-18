using System.Windows;
using System.Windows.Controls;

namespace Rwml.Win.Installer.Pages;

public partial class FinishPage : UserControl
{
    public FinishPage() => InitializeComponent();

    public bool RunAfterFinish => RunCheck.IsChecked == true;

    public void ConfigureInstall()
    {
        TitleText.Text = "安装完成";
        DescriptionText.Text =
            "RWML-Win 已成功安装到本机。\n从开始菜单或桌面快捷方式启动。";
        RunCheck.Visibility = Visibility.Visible;
    }

    public void ConfigureUpdate(string version)
    {
        TitleText.Text = "更新完成";
        DescriptionText.Text = $"RWML-Win 已更新到 {version}。";
        RunCheck.Visibility = Visibility.Visible;
    }

    public void ConfigureUninstall()
    {
        TitleText.Text = "卸载完成";
        DescriptionText.Text = "RWML-Win 已从本机移除。";
        RunCheck.Visibility = Visibility.Collapsed;
    }
}