using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages;

public partial class AboutPage : UserControl
{
    private const string RwmlUrl = "https://github.com/RWPP-Team/RWML";
    private const string ReleasesUrl = "https://github.com/RWPP-Team/RWML/releases";
    private const string RepositoryUrl = "https://rwpp-team.top/";

    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private readonly UiText _text;

    public AboutPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        _text = session.Text;
        InitializeComponent();
        ApplyLabels();
    }

    private void ApplyLabels()
    {
        PageTitle.Text = _text.T("About", "关于");
        PageSubtitle.Text = _text.T("A native Windows host for RWML.", "RWML 的原生 Windows 宿主。");
        ProductTitle.Text = _text.T("RWML for Windows", "RWML for Windows");
        ProductVersion.Text = _text.T("Software version ", "软件版本 ") + _session.WrapperVersion;
        ProductDescription.Text = _text.T(
            "This launcher replaces RWML's Swing window with a WinUI-style WPF interface. "
            + "It is installed as the game executable, so Steam starts it directly and it keeps "
            + "the Steam session while the game runs. The Java RWML engine itself is unchanged.",
            "此启动器使用 WinUI 风格的 WPF 界面替代 RWML 的 Swing 窗口。"
            + "它被安装为游戏可执行文件，Steam 直接启动它，并在游戏运行期间保持 Steam 会话。"
            + "Java 版 RWML 引擎本身未做修改。");

        DetailsTitle.Text = _text.T("This installation", "当前安装");
        var engine = string.IsNullOrEmpty(_session.InstalledVersion)
            ? _text.T("not installed", "未安装")
            : _session.InstalledVersion;
        DetailsText.Text = _text.T(
            "Game folder: " + _session.GameDirectory + "\n"
            + "Engine (game-lib.jar): " + engine + "\n"
            + "Game entry: " + (_session.IsEntryInstalled()
                ? _text.T("launcher installed", "已由启动器接管")
                : _text.T("original executable", "仍是原版可执行文件")) + "\n"
            + "Java: " + (_session.FindJavaHome() ?? _text.T("not found yet", "尚未找到")),
            "游戏目录：" + _session.GameDirectory + "\n"
            + "引擎（game-lib.jar）：" + engine + "\n"
            + "游戏入口：" + (_session.IsEntryInstalled() ? "已由启动器接管" : "仍是原版可执行文件") + "\n"
            + "Java：" + (_session.FindJavaHome() ?? "尚未找到"));

        LinksTitle.Text = _text.T("Project links", "项目链接");
        LinksHint.Text = _text.T("Links open in your default browser.",
            "链接将在默认浏览器中打开。");
        RwmlButton.Content = _text.T("RWML on GitHub", "GitHub 上的 RWML");
        ReleasesButton.Content = _text.T("Engine releases", "引擎发行版");
        RepositoryButton.Content = _text.T("Extension repository", "扩展仓库");

        CreditsTitle.Text = _text.T("Credits", "致谢");
        CreditsText.Text = _text.T(
            "RWML is developed by the RWPP Team. Rusted Warfare belongs to Corroding Games. "
            + "This wrapper replaces the game executable with a Windows launcher and never "
            + "modifies the Java project.",
            "RWML 由 RWPP Team 开发。Rusted Warfare 归 Corroding Games 所有。"
            + "本包装器用 Windows 启动器接管游戏可执行文件，不修改 Java 项目。");
    }

    private void RwmlClick(object sender, RoutedEventArgs e) => Open(RwmlUrl);

    private void ReleasesClick(object sender, RoutedEventArgs e) => Open(ReleasesUrl);

    private void RepositoryClick(object sender, RoutedEventArgs e) => Open(RepositoryUrl);

    private void Open(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception failure)
        {
            FluentDialogs.ShowInfo(_window, _text.M("common.error"), failure.Message,
                _text.M("common.close"));
        }
    }
}
