using Rwml.Win.Launcher.Localization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Rwml.Win.Core.Config;
using Rwml.Win.Launcher.Pages;
using Rwml.Win.Launcher.Services;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace Rwml.Win.Launcher;

public partial class MainWindow : FluentWindow
{
    private readonly LauncherSession _session;
    private readonly Dictionary<string, UserControl> _pages = new(StringComparer.Ordinal);
    private string _current;
    private bool _ready;
    private LauncherTheme _theme;
    private LauncherBackdrop _backdrop;
    private HwndSource? _appearanceSource;
    private DispatcherOperation? _appearanceUpdate;
    private (ApplicationTheme Theme, WindowBackdropType Backdrop, Color Accent)? _appliedAppearance;

    public MainWindow(LauncherSession session)
    {
        _session = session;
        _current = session.ManagerMode ? "extensions" : "launch";
        InitializeComponent();
        ApplyAppearance(LauncherSettings.Load());
        ApplyLanguage();
        _ready = true;
        ShowPage(_current);
    }

    public LauncherSession Session => _session;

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
        _appliedAppearance = null;
        UpdateAppearance();
    }

    protected override void OnClosed(EventArgs e)
    {
        _appearanceUpdate?.Abort();
        if (_appearanceSource is { IsDisposed: false } source)
            source.RemoveHook(WatchAppearance);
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


    public bool GameActive => _pages.GetValueOrDefault("launch") is LaunchPage { IsActive: true };

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_pages.GetValueOrDefault("launch") is LaunchPage { IsRunning: true })
        {
            e.Cancel = true;
            Hide();
        }
    }

    public void RefreshUi()
    {
        var current = _current;
        ApplyLanguage();
        // Language changes rebuild page labels; drop cached instances so they pick up the new text.
        // Preserve the live process, cancellation controls and progress when changing languages.
        var active = GameActive ? _pages["launch"] : null;
        _pages.Clear();
        if (active is not null) _pages["launch"] = active;
        ShowPage(current);
    }

    public void Navigate(string key) => ShowPage(key);

    private string[] GetExtensionArchives(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return [];
        }

        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (!e.AllowedEffects.HasFlag(DragDropEffects.Copy)
            || _pages.GetValueOrDefault("extensions") is ExtensionsPage { IsImporting: true }
            || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            return [];
        }

        var archives = paths.Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                                           || path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (archives.Length > 0)
        {
            e.Effects = DragDropEffects.Copy;
        }

        return archives;
    }

    private void PreviewFileDrag(object sender, DragEventArgs e) => GetExtensionArchives(e);

    private async void DropFiles(object sender, DragEventArgs e)
    {
        var archives = GetExtensionArchives(e);
        if (archives.Length == 0)
        {
            return;
        }

        ShowPage("extensions");
        await ((ExtensionsPage)PageHost.Content).ImportFilesAsync(archives);
    }

    private void ApplyLanguage()
    {
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentUICulture.IetfLanguageTag);
        var title = Strings.LauncherTitle;
        Title = title;
        WindowTitleBar.Title = title;
        BrandTitle.Text = Strings.LauncherBrandName;
        BrandSubtitle.Text = Strings.NativeWindowsLauncher;
        SidebarGame.Text = Path.GetFileName(_session.GameDirectory);
        SidebarGame.ToolTip = _session.GameDirectory;
        SidebarVersion.Text = "RWML Win " + _session.WrapperVersion;

        NavPanel.Children.Clear();
        AddNav("launch", SymbolRegular.Play24, Strings.Play);
        AddNav("extensions", SymbolRegular.PuzzleCube24, Strings.ExtensionsTitle);
        AddNav("repository", SymbolRegular.ArrowDownload24, Strings.Repository);
        AddNav("settings", SymbolRegular.Settings24, Strings.Settings);
        AddNav("about", SymbolRegular.Info24, Strings.About);
    }

    private void AddNav(string key, SymbolRegular symbol, string label)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new SymbolIcon
        {
            Symbol = symbol,
            FontSize = 17,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new WpfTextBlock
        {
            Text = label,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var button = new RadioButton
        {
            GroupName = "RwmlNav",
            Style = (Style)FindResource("NavItem"),
            Content = content,
            Tag = key,
            IsChecked = key == _current,
        };
        button.Click += (_, _) => ShowPage(key);
        NavPanel.Children.Add(button);
    }

    private void ShowPage(string key)
    {
        if (!_ready)
        {
            _current = key;
            return;
        }

        _current = key;
        foreach (var button in NavPanel.Children.OfType<RadioButton>())
        {
            button.IsChecked = Equals(button.Tag, key);
        }
        // Keep one instance per page so switching away and back preserves install progress,
        // entered fields, loaded catalogs and search text.
        if (!_pages.TryGetValue(key, out var page))
        {
            page = key switch
            {
                "extensions" => new ExtensionsPage(_session, this),
                "repository" => new RepositoryPage(_session, this),
                "settings" => new SettingsPage(_session, this),
                "about" => new AboutPage(_session, this),
                _ => new LaunchPage(_session, this),
            };
            _pages[key] = page;
        }

        PageHost.Content = page;
    }
}
