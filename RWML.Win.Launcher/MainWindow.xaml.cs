using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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

    public MainWindow(LauncherSession session)
    {
        _session = session;
        _current = session.ManagerMode ? "extensions" : "launch";
        InitializeComponent();
        SystemThemeWatcher.Watch(this);
        ApplyLanguage();
        _ready = true;
        ShowPage(_current);
    }

    public LauncherSession Session => _session;

    public UiText Text => _session.Text;

    public void RefreshUi()
    {
        var current = _current;
        ApplyLanguage();
        // Language changes rebuild page labels; drop cached instances so they pick up the new text.
        _pages.Clear();
        ShowPage(current);
    }

    public void Navigate(string key) => ShowPage(key);

    private string[] GetJarFiles(DragEventArgs e)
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

        var jars = paths.Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (jars.Length > 0)
        {
            e.Effects = DragDropEffects.Copy;
        }

        return jars;
    }

    private void PreviewFileDrag(object sender, DragEventArgs e) => GetJarFiles(e);

    private async void DropFiles(object sender, DragEventArgs e)
    {
        var jars = GetJarFiles(e);
        if (jars.Length == 0)
        {
            return;
        }

        ShowPage("extensions");
        await ((ExtensionsPage)PageHost.Content).ImportFilesAsync(jars);
    }

    private void ApplyLanguage()
    {
        var text = _session.Text;
        var title = _session.Messages.Text("launcher.title");
        Title = title;
        WindowTitleBar.Title = title;
        BrandTitle.Text = title;
        BrandSubtitle.Text = text.T("Native Windows launcher", "( •̀ ω •́ )✧");
        SidebarGame.Text = Path.GetFileName(_session.GameDirectory);
        SidebarGame.ToolTip = _session.GameDirectory;
        SidebarVersion.Text = "RWML Win " + _session.WrapperVersion;

        NavPanel.Children.Clear();
        AddNav("launch", SymbolRegular.Play24, text.T("Play", "启动游戏"));
        AddNav("extensions", SymbolRegular.PuzzleCube24, text.M("extensions.title"));
        AddNav("repository", SymbolRegular.ArrowDownload24, text.T("Repository", "扩展仓库"));
        AddNav("settings", SymbolRegular.Settings24, text.T("Settings", "设置"));
        AddNav("about", SymbolRegular.Info24, text.T("About", "关于"));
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
