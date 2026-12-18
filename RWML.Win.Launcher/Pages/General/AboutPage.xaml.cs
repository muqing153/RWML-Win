using Rwml.Win.Launcher.Localization;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages.General;

public partial class AboutPage : UserControl
{
    private const string RwmlUrl = "https://github.com/RWPP-Team/RWML";
    private const string RwmlWinUrl = "https://github.com/muqing153/RWML-Win";

    private readonly MainWindow _window;

    public AboutPage(LauncherSession session, MainWindow window)
    {
        _window = window;
        InitializeComponent();
        ProductVersion.Text = Strings.SoftwareVersion + session.WrapperVersion;
        InstallationPath.Text = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    }

    private void RwmlClick(object sender, RoutedEventArgs e) => Open(RwmlUrl);

    private void RwmlWinClick(object sender, RoutedEventArgs e) => Open(RwmlWinUrl);

    private void Open(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception failure)
        {
            FluentDialogs.ShowInfo(_window, Strings.CommonError, failure.Message,
                Strings.CommonClose);
        }
    }
}
