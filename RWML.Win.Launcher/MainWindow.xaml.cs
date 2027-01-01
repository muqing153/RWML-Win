using Rwml.Win.Launcher.Localization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Pages.Extensions;
using Rwml.Win.Launcher.Pages.General;
using Rwml.Win.Launcher.Pages.Launch;
using Rwml.Win.Launcher.Services;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Rwml.Win.Launcher;

public partial class MainWindow : FluentWindow, INavigationViewPageProvider
{
    private LauncherSession _session;
    private readonly List<(string Directory, Task<LauncherSession> Session)> _gameSessions = [];
    private bool _closed;
    private readonly Dictionary<string, UserControl> _pages = new(StringComparer.Ordinal);
    private bool _handlingArchiveDrop;
    private LauncherTheme _theme;
    private LauncherBackdrop _backdrop;
    private HwndSource? _appearanceSource;
    private bool _shellFileDropEnabled;
    private DispatcherOperation? _appearanceUpdate;
    private (ApplicationTheme Theme, WindowBackdropType Backdrop, Color Accent)? _appliedAppearance;

    public MainWindow(LauncherSession session, LauncherSettings settings, bool steamPlay = false)
    {
        _session = session;
        SteamPlay = steamPlay;
        _languagePreference = session.LanguagePreference;
        InitializeComponent();
        WindowChrome.ContentTemplate = (DataTemplate)FindResource("WindowTitleBarTemplate");
        ApplyAppearance(settings);
        ApplyLanguage();
        RootNavigation.SetPageProviderService(this);
        RootNavigation.ApplyTemplate();
        Navigate(session.ManagerMode ? "extensions" : "launch");
    }

    public LauncherSession Session => _session;
    internal bool SteamPlay { get; }

    internal void ApplyAppearance(LauncherSettings settings)
    {
        _theme = settings.Theme;
        _backdrop = settings.Backdrop;
        UpdateAppearance();
    }

    internal static bool SupportsBackdrop(LauncherBackdrop backdrop) => backdrop switch
    {
        LauncherBackdrop.Acrylic or LauncherBackdrop.MicaAlt => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621),
        LauncherBackdrop.Mica => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000),
        _ => true,
    };

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _appearanceSource = PresentationSource.FromVisual(this) as HwndSource;
        _appearanceSource?.AddHook(WatchAppearance);
        if (_appearanceSource is { } source && App.IsAdministrator() && ShellFileDrop.TryPrepareWindow(source.Handle))
        {
            AllowDrop = false;
            source.AddHook(ReceiveShellFileDrop);
            ShellFileDrop.DragAcceptFiles(source.Handle, true);
            _shellFileDropEnabled = true;
        }
        _appliedAppearance = null;
        UpdateAppearance();
    }

    protected override void OnClosed(EventArgs e)
    {
        _appearanceUpdate?.Abort();
        _closed = true;
        foreach (var (_, session) in _gameSessions) _ = DisposeGameSessionAsync(session);
        if (_appearanceSource is { IsDisposed: false } source)
        {
            if (_shellFileDropEnabled)
            {
                ShellFileDrop.Disable(source.Handle);
                source.RemoveHook(ReceiveShellFileDrop);
            }
            source.RemoveHook(WatchAppearance);
        }
        base.OnClosed(e);
    }

    private IntPtr WatchAppearance(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int settingChanged = 0x001A;
        const int systemColorChanged = 0x0015;
        const int themeChanged = 0x031A;
        const int compositionChanged = 0x031E;
        const int accentChanged = 0x0320;

        if (message is settingChanged or systemColorChanged or themeChanged or compositionChanged or accentChanged
            && _appearanceUpdate?.Status != DispatcherOperationStatus.Pending)
        {
            _appearanceUpdate = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(UpdateAppearance));
        }
        return IntPtr.Zero;
    }

    private void UpdateAppearance()
    {
        var theme = SystemParameters.HighContrast ? ApplicationTheme.HighContrast : _theme switch
        {
            LauncherTheme.Light => ApplicationTheme.Light,
            LauncherTheme.Dark => ApplicationTheme.Dark,
            _ => PersonalizationValue("AppsUseLightTheme") == 0 ? ApplicationTheme.Dark : ApplicationTheme.Light,
        };
        var backdrop = theme == ApplicationTheme.HighContrast || PersonalizationValue("EnableTransparency") == 0
            || !SystemParameters.IsGlassEnabled
            || !SupportsBackdrop(_backdrop)
            ? WindowBackdropType.None
            : _backdrop switch
            {
                LauncherBackdrop.Mica => WindowBackdropType.Mica,
                LauncherBackdrop.Acrylic => WindowBackdropType.Acrylic,
                LauncherBackdrop.MicaAlt => WindowBackdropType.Tabbed,
                LauncherBackdrop.Auto when SupportsBackdrop(LauncherBackdrop.Mica) => WindowBackdropType.Mica,
                _ => WindowBackdropType.None,
            };
        var appearance = (theme, backdrop, ApplicationAccentColorManager.GetColorizationColor());
        if (_appliedAppearance == appearance) return;

        _appliedAppearance = appearance;
        ApplicationThemeManager.Apply(theme, backdrop, updateAccent: true);
        WindowBackdropType = backdrop;
        if (backdrop == WindowBackdropType.None || (_appearanceSource is { } source
            && !WindowBackdrop.ApplyBackdrop(source.Handle, backdrop)))
        {
            WindowBackdropType = WindowBackdropType.None;
            SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        }
    }

    private static int PersonalizationValue(string name)
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        try
        {
            return Registry.GetValue(key, name, 1) is int value ? value : 1;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return 1;
        }
    }


    public bool GameActive => _pages.GetValueOrDefault("launch") is LaunchLibraryPage { IsActive: true };

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_pages.GetValueOrDefault("launch") is LaunchLibraryPage { IsRunning: true })
        {
            e.Cancel = true;
            Hide();
        }
    }

    public void RefreshUi()
    {
        var current = RootNavigation.SelectedItem?.TargetPageType;
        ApplyLanguage();
        // Language changes rebuild page labels; drop cached instances so they pick up the new text.
        // Preserve the live process, cancellation controls and progress when changing languages.
        var active = GameActive ? _pages["launch"] : null;
        _pages.Clear();
        if (active is not null) _pages["launch"] = active;
        if (current is not null) RootNavigation.ReplaceContent(current);
    }

    internal LanguagePreference LanguagePreference => _languagePreference;
    private readonly LanguagePreference _languagePreference;

    internal Task<LauncherSession> GetGameSessionAsync(GameProfile game)
    {
        if (_closed) return Task.FromCanceled<LauncherSession>(new CancellationToken(canceled: true));
        if (LauncherSettings.SameDirectory(game.Directory, _session.GameDirectory)) return Task.FromResult(_session);
        var index = _gameSessions.FindIndex(item => LauncherSettings.SameDirectory(game.Directory, item.Directory));
        if (index >= 0)
        {
            var existing = _gameSessions[index].Session;
            if (!existing.IsFaulted) return existing;
            _gameSessions.RemoveAt(index);
        }

        var session = Task.Run(() => _session.ForGame(game.Directory));
        _gameSessions.Add((game.Directory, session));
        return session;
    }

    private static async Task DisposeGameSessionAsync(Task<LauncherSession> pending)
    {
        try { (await pending.ConfigureAwait(false)).Dispose(); }
        catch (Exception) when (pending.IsFaulted) { }
    }

    internal async void RefreshExtensionSections()
    {
        if (_pages.GetValueOrDefault("extensions") is ExtensionManagerPage { IsLoaded: true } page)
            await page.LoadSectionsAsync();
    }

    public void Navigate(string key) => RootNavigation.Navigate(key);

    internal Task StartSteamGameAsync() =>
        ((LaunchLibraryPage)_pages["launch"]).StartSteamGameAsync(_session.GameDirectory);

    private string[] GetArchives(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return [];
        }

        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (!CanAcceptArchiveDrop || !e.AllowedEffects.HasFlag(DragDropEffects.Copy)
            || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            return [];
        }

        var archives = FilterArchives(paths);
        if (archives.Length > 0)
        {
            e.Effects = DragDropEffects.Copy;
        }

        return archives;
    }

    private void PreviewFileDrag(object sender, DragEventArgs e) => GetArchives(e);

    private async void DropFiles(object sender, DragEventArgs e) =>
        await ImportDroppedArchivesAsync(GetArchives(e));

    private bool CanAcceptArchiveDrop => !_closed && !_handlingArchiveDrop
        && _pages.GetValueOrDefault("mods") is not ModsPage { Busy: true }
        && _pages.GetValueOrDefault("extensions") is not ExtensionManagerPage { IsImporting: true };

    private static string[] FilterArchives(IEnumerable<string> paths) =>
        paths.Where(LauncherSession.IsImportArchive).ToArray();

    private IntPtr ReceiveShellFileDrop(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != ShellFileDrop.Message) return IntPtr.Zero;

        handled = true;
        var paths = ShellFileDrop.ReadAndRelease(wParam, CanAcceptArchiveDrop);
        if (paths.Length > 0)
            Dispatcher.InvokeAsync((Action)(async () => await ImportDroppedArchivesAsync(FilterArchives(paths))));
        return IntPtr.Zero;
    }

    internal async Task ImportDroppedArchivesAsync(string[] archives)
    {
        if (archives.Length == 0) return;
        if (!CanAcceptArchiveDrop)
        {
            FluentDialogs.ShowInfo(this, Title, Strings.ArchiveBusy, Strings.CommonClose);
            return;
        }

        _handlingArchiveDrop = true;
        try
        {
            var mods = archives.Where(LauncherSession.IsMod).ToArray();
            if (mods.Length > 0)
            {
                var onModsPage = RootNavigation.SelectedItem?.TargetPageType == typeof(ModsPage);
                Navigate("mods");
                await ((ModsPage)_pages["mods"]).ImportAsync(mods, onModsPage);
                archives = archives.Where(LauncherSession.IsExtensionArchive).ToArray();
                if (archives.Length == 0) return;
            }

            var settings = LauncherSettings.Load();
            var destination = new System.Windows.Controls.ComboBox { MinWidth = 280 };
            System.Windows.Automation.AutomationProperties.SetName(destination, Strings.ExtensionsImportDestination);
            var globalOption = new ComboBoxItem
            {
                Content = Strings.GlobalExtensions,
                Tag = new ExtensionImportTarget(null),
                ToolTip = LauncherSettings.GlobalExtensionDirectory,
            };
            destination.Items.Add(globalOption);
            destination.SelectedItem = globalOption;
            var defaultGame = settings.DefaultGame;
            foreach (var game in settings.OrderedGames())
            {
                var unavailable = !GameLocator.IsSupportedDirectory(game.Directory) ? Strings.ThisFolderDoesNotContainGame
                    : !GameInstaller.HasRwmlEngine(game.Directory) ? Strings.RwmlEngineRequiredForExtensions
                    : null;
                var option = new ComboBoxItem
                {
                    Content = game.Name,
                    Tag = new ExtensionImportTarget(game.Directory),
                    IsEnabled = unavailable is null,
                    ToolTip = unavailable ?? game.Directory,
                };
                ToolTipService.SetShowOnDisabled(option, true);
                destination.Items.Add(option);
                if (game != defaultGame) continue;

                var customDirectory = game.CustomExtensionDirectory;
                if (!string.IsNullOrWhiteSpace(customDirectory))
                {
                    var customOption = new ComboBoxItem
                    {
                        Content = game.Name + " · " + Strings.CustomExtensionDirectory,
                        Tag = new ExtensionImportTarget(game.Directory, customDirectory),
                        IsEnabled = unavailable is null,
                        ToolTip = unavailable ?? customDirectory,
                    };
                    ToolTipService.SetShowOnDisabled(customOption, true);
                    destination.Items.Add(customOption);
                    if (customOption.IsEnabled)
                        destination.SelectedItem = customOption;
                }
                else if (game.UseGlobalExtensions)
                {
                    destination.SelectedItem = globalOption;
                }
                else if (option.IsEnabled)
                {
                    destination.SelectedItem = option;
                }
            }

            var result = await FluentDialogs.ShowAsync(this, new ContentDialog
            {
                Title = Strings.ExtensionsImportDestination,
                Content = destination,
                PrimaryButtonText = Strings.CommonConfirm,
                CloseButtonText = Strings.CommonCancel,
                DefaultButton = ContentDialogButton.Primary,
            });
            if (result == ContentDialogResult.Primary
                && destination.SelectedItem is ComboBoxItem { Tag: ExtensionImportTarget importTarget } && IsLoaded)
            {
                Navigate("extensions");
                await ((ExtensionManagerPage)_pages["extensions"]).ImportFilesToAsync(archives,
                    importTarget.GameDirectory, importTarget.CustomDirectory);
            }
        }
        finally
        {
            _handlingArchiveDrop = false;
        }
    }

    private sealed record ExtensionImportTarget(string? GameDirectory, string? CustomDirectory = null);

    private void ApplyLanguage()
    {
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentUICulture.IetfLanguageTag);
        Title = Strings.LauncherTitle;
        WindowChrome.Content = Title;
        LaunchNav.Content = Strings.Play;
        ModsNav.Content = Strings.ModsTitle;
        ExtensionsNav.Content = Strings.ExtensionsTitle;
        ExtensionCatalogNav.Content = Strings.ExtensionCatalog;
        SettingsNav.Content = Strings.Settings;
        AboutNav.Content = Strings.About;
    }

    object? INavigationViewPageProvider.GetPage(Type pageType)
    {
        var item = RootNavigation.MenuItems.OfType<NavigationViewItem>()
            .Concat(RootNavigation.FooterMenuItems.OfType<NavigationViewItem>())
            .FirstOrDefault(item => item.TargetPageType == pageType);
        if (item is null) return null;
        var key = item.TargetPageTag;

        // Keep one instance per page so switching away and back preserves install progress,
        // entered fields, loaded catalogs and search text.
        if (!_pages.TryGetValue(key, out var page))
        {
            page = key switch
            {
                "mods" => new ModsPage(this),
                "extensions" => new ExtensionManagerPage(this),
                "extension-catalog" => new ExtensionCatalogPage(_session, this),
                "settings" => new SettingsPage(_session, this),
                "about" => new AboutPage(_session, this),
                _ => new LaunchLibraryPage(_session, this),
            };
            _pages[key] = page;
        }

        return page;
    }
}
