using Rwml.Win.Launcher.Localization;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Repository;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;
using InfoBarSeverity = Wpf.Ui.Controls.InfoBarSeverity;

namespace Rwml.Win.Launcher.Pages.General;

public partial class SettingsPage : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private bool _applying;
    private bool _busy;
    private string _displayedJavaPath = string.Empty;

    private LauncherUpdate.Release? _release;
    private CancellationTokenSource? _download;
    private string? _package;
    private bool _handedOff;

    public SettingsPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        InitializeComponent();
        _window.Closed += (_, _) =>
        {
            if (_handedOff) return;
            _download?.Cancel();
            if (_package is not null) LauncherUpdate.DeletePackage(_package);
        };
        ApplyLabels();
        var settings = LauncherSettings.Load();
        KeepOpenSwitch.IsChecked = settings.KeepLauncherOpen;
        LoadAppearance(settings);
        LoadLanguage();
        RefreshJava();
        RefreshRepositorySource();
        RefreshWrapper();
    }

    private async void UpdateClick(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try
        {
            if (_release?.Package is null)
            {
                UpdateStatus.Text = Strings.UpdateChecking;
                ReleaseButton.Visibility = Visibility.Collapsed;
                _release = await LauncherUpdate.CheckAsync();
                UpdateStatus.Text = _release is null ? Strings.UpdateUpToDate
                    : string.Format(_release.Package is null ? Strings.UpdatePackageUnavailable : Strings.UpdateAvailable,
                        _release.Version);
                ReleaseButton.Visibility = _release is null ? Visibility.Collapsed : Visibility.Visible;
                return;
            }

            if (_package is null)
            {
                using var download = new CancellationTokenSource();
                _download = download;
                UpdateProgress.Value = 0;
                UpdateProgress.Maximum = _release.Size;
                UpdateProgress.Visibility = Visibility.Visible;
                CancelUpdateButton.Visibility = Visibility.Visible;
                var progress = new Progress<long>(bytes =>
                {
                    if (_download != download) return;
                    UpdateProgress.Value = bytes;
                    UpdateStatus.Text = bytes == _release.Size ? Strings.UpdateVerifying
                        : string.Format(Strings.UpdateDownloading, (double)bytes / _release.Size);
                });
                _package = await LauncherUpdate.DownloadAsync(_release, progress, download.Token);
                if (download.IsCancellationRequested)
                {
                    LauncherUpdate.DeletePackage(_package);
                    _package = null;
                    UpdateStatus.Text = Strings.UpdateCancelled;
                    return;
                }
            }

            if (_window.GameActive || LauncherUpdate.GameInUse())
            {
                UpdateStatus.Text = Strings.UpdateWaitForGame;
                return;
            }

            LauncherUpdate.InstallAfterExit(_package, _release);
            _handedOff = true;
            Application.Current.Shutdown();
        }
        catch (OperationCanceledException) when (_download?.IsCancellationRequested == true)
        {
            UpdateStatus.Text = Strings.UpdateCancelled;
        }
        catch (Exception failure)
        {
            UpdateStatus.Text = string.Format(Strings.UpdateFailed, failure.Message);
        }
        finally
        {
            _download = null;
            CancelUpdateButton.Visibility = Visibility.Collapsed;
            UpdateProgress.Visibility = _package is not null ? Visibility.Visible : Visibility.Collapsed;
            UpdateButton.Content = _package is not null ? Strings.UpdateInstallAndRestart
                : _release?.Package is not null ? Strings.UpdateDownloadAndInstall : Strings.CheckLauncherUpdate;
            UpdateButton.IsEnabled = !_handedOff;
        }
    }

    private void CancelUpdateClick(object sender, RoutedEventArgs e) => _download?.Cancel();

    private void ReleaseClick(object sender, RoutedEventArgs e) => Open(_release?.Page ?? LauncherUpdate.ReleasesUrl);

    private void ApplyLabels()
    {
        CurrentVersionText.Text = string.Format(Strings.LauncherCurrentVersion, _session.WrapperVersion);
        LogTitle.Text = Strings.LauncherLog + _session.LogPath;
    }

    private void RefreshRepositorySource()
    {
        var location = _session.Repository.Location;
        SourceBox.Text = location == new Uri(RepositoryConfig.DefaultIndex)
            ? RepositoryConfig.OfficialWebsite
            : location.AbsoluteUri;
        SourceOverrideHint.Visibility = string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable(RepositoryConfig.EnvironmentVariable))
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void SaveSourceClick(object sender, RoutedEventArgs e)
    {
        var value = SourceBox.Text.Trim();
        if (value.Length == 0)
        {
            SourceStatus.Text = Strings.EnterACatalogAddressFirst;
            return;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            SourceStatus.Text = Strings.TheCatalogAddressMustBeAn;
            return;
        }

        SaveRepositorySource(uri == new Uri(RepositoryConfig.OfficialWebsite)
            ? RepositoryConfig.DefaultIndex : value);
    }

    private void ResetSourceClick(object sender, RoutedEventArgs e) =>
        SaveRepositorySource(RepositoryConfig.DefaultIndex, reset: true);

    private void SaveRepositorySource(string index, bool reset = false)
    {
        try
        {
            _session.UseRepositoryIndex(index);
            RefreshRepositorySource();
            SourceStatus.Text = reset && _session.Repository.Location == new Uri(RepositoryConfig.DefaultIndex)
                ? Strings.TheDefaultCatalogIsInUse
                : Strings.CatalogAddressSaved;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SourceStatus.Text = failure.Message;
        }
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
        var system = JavaRuntime.BestSystemHome(required: 1);
        var home = configured ?? JavaRuntime.BestSystemHome() ?? JavaRuntime.CachedHome() ?? system;
        _displayedJavaPath = home ?? string.Empty;
        GlobalJavaPath.Text = _displayedJavaPath;
        UpdateJavaInstallButton();
    }

    private void UpdateJavaInstallButton()
    {
        var systemVersion = JavaRuntime.VersionOf(JavaRuntime.BestSystemHome(required: 1));
        ProvisionButton.Content = systemVersion > 0 ? Strings.UpgradeSystemJava : Strings.InstallSystemJava;
        ProvisionButton.IsEnabled = !_busy && systemVersion < JavaRuntime.RequiredFeatureVersion;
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
        ApplyGlobalJavaButton.IsEnabled = false;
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
            ShowJavaInfo(InfoBarSeverity.Informational, Strings.PreparingJava25);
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
                ShowJavaInfo(InfoBarSeverity.Error, Strings.JavaSystemInstallFailed);
                return;
            }

            var home = await Task.Run(JavaRuntime.ActivateSystemJava)
                ?? throw new IOException(Strings.JavaSystemInstallFailed);
            _session.Log("Installed Java 25: " + home);
            if (GlobalJavaPath.Text == _displayedJavaPath) RefreshJava();
            ShowJavaInfo(InfoBarSeverity.Success, Strings.Java25IsReady + home);
        }
        catch (Exception failure)
        {
            ShowJavaInfo(InfoBarSeverity.Error, failure.Message);
            _session.Log("Java provisioning failed: " + failure);
        }
        finally
        {
            _busy = false;
            JavaProgress.IsIndeterminate = false;
            JavaProgress.Visibility = Visibility.Collapsed;
            ApplyGlobalJavaButton.IsEnabled = true;
            UpdateJavaInstallButton();
        }
    }

    private void GlobalJavaPathChanged(object sender, TextChangedEventArgs e)
    {
        if (!_busy && JavaInfo is not null) JavaInfo.IsOpen = false;
    }

    private void BrowseGlobalJavaClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Strings.GlobalJavaTitle };
        if (Directory.Exists(GlobalJavaPath.Text)) dialog.InitialDirectory = GlobalJavaPath.Text;
        if (dialog.ShowDialog(_window) == true) GlobalJavaPath.Text = dialog.FolderName;
    }

    private void ResetGlobalJavaClick(object sender, RoutedEventArgs e)
    {
        GlobalJavaPath.Clear();
        ShowJavaInfo(InfoBarSeverity.Informational, Strings.ApplyGlobalJavaAutomatic);
    }

    private void ApplyGlobalJavaClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        try
        {
            var input = GlobalJavaPath.Text;
            var home = string.IsNullOrWhiteSpace(input) ? null : JavaRuntime.NormalizeHome(input);
            if (home is not null)
            {
                JavaRuntime.RefreshDetection();
                if (JavaRuntime.VersionOf(home) < JavaRuntime.RequiredFeatureVersion)
                    throw new ArgumentException(Strings.Java25Missing);
            }

            var settings = LauncherSettings.Load();
            if (settings.GlobalJavaHome != home)
            {
                settings.GlobalJavaHome = home;
                settings.Save();
            }

            RefreshJava();
            ShowJavaInfo(InfoBarSeverity.Success, Strings.GlobalJavaSettingsApplied);
        }
        catch (Exception failure)
        {
            ShowJavaInfo(InfoBarSeverity.Error, failure.Message);
        }
    }

    private void ShowJavaInfo(InfoBarSeverity severity, string message)
    {
        JavaInfo.Severity = severity;
        JavaInfo.Message = message;
        JavaInfo.IsOpen = true;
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
