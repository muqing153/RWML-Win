using Rwml.Win.Launcher.Localization;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    private string? _runtimeDirectory;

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
        FolderPath.Text = _session.GameDirectory;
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
        LanguageBox.SelectedItem = choices.FirstOrDefault(choice => choice.Tag == _session.LanguagePreference.Language)
            ?? choices[0];
        _applying = false;
    }

    private void RefreshJava()
    {
        var system = JavaRuntime.BestSystemHome(required: 1);
        var systemVersion = JavaRuntime.VersionOf(system);
        var needsUpgrade = systemVersion > 0 && systemVersion < JavaRuntime.RequiredFeatureVersion;
        var bundled = _session.BundledJavaHome();
        var current = _session.FindJavaHome();
        if (system is not null)
        {
            var source = needsUpgrade ? Strings.JavaUpgradeRequired : Strings.JavaSystemRuntime;
            JavaStatus.Text = Strings.JavaVersionLabel + systemVersion + " · " + source + "\n" + system;
        }
        else if (current is null)
        {
            JavaStatus.Text = Strings.NoJava25RuntimeFoundYet;
        }
        else
        {
            var source = bundled is not null
                ? Strings.BundledWithTheGame
                : Strings.SystemOrCachedRuntime;
            JavaStatus.Text = Strings.JavaVersionLabel + JavaRuntime.VersionOf(current) + " · " + source + "\n" + current;
        }

        _runtimeDirectory = system ?? current;
        OpenRuntimeButton.IsEnabled = _runtimeDirectory is not null;
        ProvisionButton.Content = needsUpgrade ? Strings.UpgradeSystemJava : Strings.InstallSystemJava;
        ProvisionButton.IsEnabled = !_busy && systemVersion < JavaRuntime.RequiredFeatureVersion;
        DetectButton.IsEnabled = !_busy;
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
        DetectButton.IsEnabled = false;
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
            JavaProgressText.Visibility = Visibility.Visible;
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
            RefreshWrapper();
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
        RefreshJava();
        JavaProgressText.Visibility = Visibility.Visible;
        JavaProgressText.Text = _session.FindJavaHome() is { } home
            ? Strings.Using + home
            : Strings.StillNoJava25RuntimeInstall;
    }

    private void OpenRuntimeClick(object sender, RoutedEventArgs e)
    {
        if (_runtimeDirectory is not null) Open(_runtimeDirectory);
    }

    private void ChangeFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Strings.SelectTheRustedWarfareGameFolder,
            Multiselect = false,
            InitialDirectory = Directory.Exists(FolderPath.Text) ? FolderPath.Text : _session.GameDirectory,
        };
        if (dialog.ShowDialog(_window) != true)
        {
            return;
        }

        ChangeGameFolder(dialog.FolderName);
    }

    private void FolderPathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ChangeGameFolder(FolderPath.Text);
    }

    private void ChangeGameFolder(string input)
    {
        if (_window.GameActive)
        {
            ShowError(Strings.ExitTheGameBeforeSwitchingFolders);
            return;
        }

        var folder = input.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(folder) || !GameLocator.IsGameDirectory(folder))
        {
            ShowError(Strings.ThisFolderDoesNotContainGame);
            return;
        }

        var fullPath = Path.GetFullPath(folder);
        if (string.Equals(Path.TrimEndingDirectorySeparator(fullPath),
            Path.TrimEndingDirectorySeparator(_session.GameDirectory), StringComparison.OrdinalIgnoreCase))
        {
            FolderPath.Text = _session.GameDirectory;
            return;
        }

        if (_session.SessionMode)
        {
            ShowError(Strings.SteamStartedThisLauncherAsThe);
            return;
        }

        var settings = LauncherSettings.Load();
        settings.GameDirectory = fullPath;
        try
        {
            settings.Save();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
            return;
        }

        RestartLauncher();
    }

    private void RestartLauncher()
    {
        var executable = Environment.ProcessPath
            ?? Path.Combine(AppContext.BaseDirectory, "RWML.Launcher.exe");
        try
        {
            var restart = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
            };
            restart.Environment["RWML_RESTART_PARENT"] = Environment.ProcessId.ToString();
            Process.Start(restart);
            Application.Current.Shutdown(0);
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private void OpenDataClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_session.DataDirectory);
        Open(_session.DataDirectory);
    }

    private void OpenGameClick(object sender, RoutedEventArgs e) => Open(_session.GameDirectory);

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
