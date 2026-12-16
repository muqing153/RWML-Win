using Rwml.Win.Launcher.Localization;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages.General;

public partial class AboutPage : UserControl
{
    private const string RwmlUrl = "https://github.com/RWPP-Team/RWML";
    private const string ReleasesUrl = "https://github.com/RWPP-Team/RWML/releases";
    private const string RepositoryUrl = "https://rwpp-team.top/";

    private readonly LauncherSession _session;
    private readonly MainWindow _window;

    public AboutPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        InitializeComponent();
        ApplyLabels();
    }

    private void ApplyLabels()
    {
        ProductVersion.Text = Strings.SoftwareVersion + _session.WrapperVersion;

        var engine = string.IsNullOrEmpty(_session.InstalledVersion)
            ? Strings.NotInstalled
            : _session.InstalledVersion;
        var gameEntry = _session.IsEntryInstalled() ? Strings.LauncherInstalled : Strings.OriginalExecutable;
        var java = _session.FindJavaHome() ?? Strings.JavaNotFoundYet;
        DetailsText.Text = string.Format(Strings.InstallationDetails, _session.GameDirectory, engine, gameEntry, java);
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
            FluentDialogs.ShowInfo(_window, Strings.CommonError, failure.Message,
                Strings.CommonClose);
        }
    }
}
