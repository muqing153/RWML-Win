using Rwml.Win.Launcher.Localization;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages;

public partial class SettingsPage : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private bool _applying;
    private bool _busy;

    public SettingsPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        InitializeComponent();
        ApplyLabels();
        var settings = LauncherSettings.Load();
        KeepOpenSwitch.IsChecked = settings.KeepLauncherOpen;
        LoadAppearance(settings);
        LoadLanguage();
        RefreshJava();
        RefreshWrapper();
    }

    private void ApplyLabels()
    {
        LogTitle.Text = Strings.LauncherLog + _session.LogPath;
    }

    private sealed record AppearanceChoice<T>(T Value, string Label);

    private void LoadAppearance(LauncherSettings settings)
    {
        _applying = true;
        var themes = new AppearanceChoice<LauncherTheme>[]
        {
            new(LauncherTheme.System, Strings.SystemDefault),
            new(LauncherTheme.Light, Strings.AppearanceLight),
            new(LauncherTheme.Dark, Strings.AppearanceDark),
        };
        var backdrops = new AppearanceChoice<LauncherBackdrop>[]
        {
            new(LauncherBackdrop.Auto, Strings.AppearanceAutomatic),
            new(LauncherBackdrop.Mica, Strings.AppearanceMica),
            new(LauncherBackdrop.Acrylic, Strings.AppearanceAcrylic),
            new(LauncherBackdrop.MicaAlt, Strings.AppearanceMicaAlt),
            new(LauncherBackdrop.Solid, Strings.AppearanceSolid),
        };
        var supported = backdrops.Where(choice => MainWindow.SupportsBackdrop(choice.Value)).ToArray();
        ThemeBox.ItemsSource = themes;
        ThemeBox.SelectedItem = themes.First(choice => choice.Value == settings.Theme);
        BackdropBox.ItemsSource = supported;
        BackdropBox.SelectedItem = supported.FirstOrDefault(choice => choice.Value == settings.Backdrop)
            ?? supported.First(choice => choice.Value == LauncherBackdrop.Solid);
        _applying = false;
    }

    private void AppearanceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applying) return;

        var settings = LauncherSettings.Load();
        if (sender == ThemeBox && ThemeBox.SelectedItem is AppearanceChoice<LauncherTheme> theme)
            settings.Theme = theme.Value;
        else if (sender == BackdropBox && BackdropBox.SelectedItem is AppearanceChoice<LauncherBackdrop> backdrop)
            settings.Backdrop = backdrop.Value;
        else
            return;

        try
        {
            settings.Save();
            _window.ApplyAppearance(settings);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            LoadAppearance(LauncherSettings.Load());
            ShowError(failure.Message);
        }
    }

    private void LoadLanguage()
    {
        _applying = true;
        var choices = LanguagePreference.Choices
            .Select(choice => new LanguageChoice(choice.Tag,
                choice.Tag == "system"
                    ? Strings.SystemDefault
                    : choice.Name))
            .ToArray();
        LanguageBox.ItemsSource = choices;
        LanguageBox.SelectedItem = choices.FirstOrDefault(choice => choice.Tag == _window.LanguagePreference.Language)
            ?? choices[0];
        _applying = false;
    }

    private void RefreshJava()
    {
        var configured = LauncherSettings.Load().GlobalJavaHome;
        var detected = JavaRuntime.BestSystemHome(required: 1) ?? JavaRuntime.CachedHome();
        GlobalJavaPath.Text = configured ?? string.Empty;
        var home = configured ?? detected;
        var version = JavaRuntime.VersionOf(home);
        var systemVersion = JavaRuntime.VersionOf(JavaRuntime.BestSystemHome(required: 1));
        ProvisionButton.Content = systemVersion > 0 ? Strings.UpgradeSystemJava : Strings.InstallSystemJava;
        ProvisionButton.IsEnabled = !_busy && systemVersion < JavaRuntime.RequiredFeatureVersion;
        JavaStatus.Text = version >= JavaRuntime.RequiredFeatureVersion
            ? Strings.JavaVersionLabel + version + " · " + home
            : Strings.Java25Missing + (home is null ? string.Empty : "\n" + home);
    }

    private void RefreshWrapper()
    {
        var entry = _session.IsEntryInstalled();
        var engine = string.IsNullOrEmpty(_session.InstalledVersion)
            ? Strings.NotInstalled
            : _session.InstalledVersion;
        var gameEntry = entry ? Strings.GameEntryInstalled : Strings.GameEntryNotInstalled;
        WrapperInfo.Text = string.Format(Strings.WrapperInfo, _session.WrapperVersion, engine, gameEntry);
    }

    private void KeepOpenClick(object sender, RoutedEventArgs e)
    {
        var settings = LauncherSettings.Load();
        var previous = settings.KeepLauncherOpen;
        settings.KeepLauncherOpen = KeepOpenSwitch.IsChecked == true;
        try
        {
            settings.Save();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            KeepOpenSwitch.IsChecked = previous;
            ShowError(failure.Message);
        }
    }

    private void LanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applying || LanguageBox.SelectedItem is not LanguageChoice choice)
        {
            return;
        }

        try
        {
            _session.LanguagePreference.SetLanguage(choice.Tag);
            LauncherCulture.Apply(choice.Tag);
            _session.Log("Language changed to " + choice.Tag);
            Dispatcher.BeginInvoke(new Action(() => _window.RefreshUi()));
        }
        catch (ArgumentException failure)
        {
            ShowError(failure.Message);
        }
    }

    private async void ProvisionClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !ProvisionButton.IsEnabled)
        {
            return;
        }

        _busy = true;
        ProvisionButton.IsEnabled = false;
        try
        {
            var action = (string)ProvisionButton.Content;
            if (!await FluentDialogs.ConfirmAsync(_window, action, Strings.Java25WillBeDownloadedFrom,
                action, Strings.CommonCancel))
            {
                return;
            }

            JavaProgress.Visibility = Visibility.Visible;
            JavaProgress.IsIndeterminate = true;
            JavaProgressText.Text = Strings.PreparingJava25;
            var executable = Environment.ProcessPath
                ?? Path.Combine(AppContext.BaseDirectory, "RWML.Launcher.exe");
            var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                start.ArgumentList.Add(typeof(App).Assembly.Location);
            }
            start.ArgumentList.Add(App.InstallSystemJavaArgument);
            using var process = Process.Start(start) ?? throw new IOException(Strings.JavaSystemInstallFailed);
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
            {
                JavaProgressText.Text = Strings.JavaSystemInstallFailed;
                return;
            }

            var home = await Task.Run(JavaRuntime.ActivateSystemJava)
                ?? throw new IOException(Strings.JavaSystemInstallFailed);
            _session.Log("Installed Java 25: " + home);
            JavaProgressText.Text = Strings.Java25IsReady + home;
        }
        catch (Exception failure)
        {
            JavaProgressText.Visibility = Visibility.Visible;
            JavaProgressText.Text = failure.Message;
            _session.Log("Java provisioning failed: " + failure);
        }
        finally
        {
            _busy = false;
            JavaProgress.IsIndeterminate = false;
            JavaProgress.Visibility = Visibility.Collapsed;
            RefreshJava();
        }
    }

    private void DetectClick(object sender, RoutedEventArgs e)
    {
        JavaRuntime.RefreshDetection();
        var input = GlobalJavaPath.Text;
        RefreshJava();
        if (string.IsNullOrWhiteSpace(input) && string.IsNullOrWhiteSpace(GlobalJavaPath.Text))
            GlobalJavaPath.Text = JavaRuntime.BestSystemHome() ?? JavaRuntime.CachedHome() ?? string.Empty;
        else if (!string.IsNullOrWhiteSpace(input))
            GlobalJavaPath.Text = input;
    }

    private void BrowseGlobalJavaClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Strings.GlobalJavaTitle };
        if (Directory.Exists(GlobalJavaPath.Text)) dialog.InitialDirectory = GlobalJavaPath.Text;
        if (dialog.ShowDialog(_window) == true) GlobalJavaPath.Text = dialog.FolderName;
    }

    private void SaveGlobalJavaClick(object sender, RoutedEventArgs e) => SaveGlobalJava(GlobalJavaPath.Text);
    private void ResetGlobalJavaClick(object sender, RoutedEventArgs e) => SaveGlobalJava(null);

    private void SaveGlobalJava(string? input)
    {
        try
        {
            var home = input is null ? null : JavaRuntime.NormalizeHome(input);
            if (home is not null && JavaRuntime.VersionOf(home) < JavaRuntime.RequiredFeatureVersion)
                throw new ArgumentException(Strings.Java25Missing);
            var settings = LauncherSettings.Load();
            settings.GlobalJavaHome = home;
            settings.Save();
            RefreshJava();
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private void OpenLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _session.EnsureLogExists();
            Open(_session.LogPath);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
        }
    }

    private void ClearLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _session.ClearLog();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
        }
    }

    private void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private void ShowError(string message) =>
        FluentDialogs.ShowInfo(_window, Strings.CommonError, message, Strings.CommonClose);

    private sealed record LanguageChoice(string Tag, string Label);
}
