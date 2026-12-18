using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace Rwml.Win.Installer;

public partial class App : Application
{
    /// <summary>品牌强调色，与启动器及界面原型保持一致，不跟随系统主题色。</summary>
    private static readonly Color BrandAccent = Color.FromRgb(0x00, 0x5F, 0xB8);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 固定强调色为品牌蓝，覆盖系统主题色。
        ApplicationAccentColorManager.Apply(BrandAccent, ApplicationTheme.Light, false, false);

        var options = InstallerOptions.Parse(e.Args);
        var window = new MainWindow(options);
        MainWindow = window;
        window.Show();
    }
}