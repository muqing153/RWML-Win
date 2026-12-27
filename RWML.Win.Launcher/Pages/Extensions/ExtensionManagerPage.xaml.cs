using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Localization;
using Rwml.Win.Launcher.Services;
using CardExpander = Wpf.Ui.Controls.CardExpander;

namespace Rwml.Win.Launcher.Pages.Extensions;

public partial class ExtensionManagerPage : UserControl
{
    private readonly MainWindow _window;
    private readonly Dictionary<string, GameSection> _games = new(StringComparer.OrdinalIgnoreCase);
    private readonly InstalledExtensionsView _global;
    private readonly CardExpander _globalSection;
    private string? _defaultGameDirectory;
    private readonly SemaphoreSlim _sectionsLoad = new(1, 1);

    public ExtensionManagerPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        var library = LauncherSession.CreateLibrary(LauncherSettings.GlobalExtensionDirectory, LauncherSettings.DataRoot);
        _global = new InstalledExtensionsView(window.Session, window, library: library, global: true);
        _globalSection = MakeSection(Strings.GlobalExtensions, _global, expanded: false, refresh: _global.RefreshInstalled);
        _global.ArchivesChanged += (_, _) =>
        {
            foreach (var section in _games.Values.Where(section => section.UsesGlobal))
                section.VisibleExtensions.RefreshInstalled();
        };
        Loaded += async (_, _) => await LoadSectionsAsync();
    }

    internal bool IsImporting => _global.IsImporting
        || _games.Values.Any(game => game.Local.IsImporting || game.VisibleExtensions.IsImporting);

    internal async Task ImportFilesAsync(string[] archives)
    {
        if (IsImporting) return;
        await LoadSectionsAsync();
        if (IsImporting) return;
        var settings = LauncherSettings.Load();
        var game = settings.DefaultGame;
        if (game is null || !_games.TryGetValue(game.Directory, out var section))
        {
            var message = settings.Games.Count == 0 ? Strings.AddGameHint
                : game is null ? Strings.ChooseDefaultGameBeforeImport
                : game.IsRwx ? Strings.RwxMissingExecutable : Strings.ThisFolderDoesNotContainGame;
            FluentDialogs.ShowInfo(_window, Strings.ExtensionsImport, message, Strings.CommonClose);
            return;
        }

        await ImportIntoGameAsync(archives, game.Directory, section);
    }

    internal async Task ImportFilesToAsync(string[] archives, string? gameDirectory, string? customDirectory = null)
    {
        if (IsImporting) return;
        await LoadSectionsAsync();
        if (IsImporting) return;
        if (gameDirectory is null && string.IsNullOrWhiteSpace(customDirectory))
        {
            _globalSection.IsExpanded = true;
            _globalSection.BringIntoView();
            await _global.ImportFilesAsync(archives);
            return;
        }

        if (gameDirectory is null) return;
        var game = LauncherSettings.Load().FindGame(gameDirectory);
        if (game is null || !GameLocator.IsSupportedDirectory(gameDirectory)
            || !_games.TryGetValue(gameDirectory, out var section))
        {
            var message = game is { IsRwx: true } ? Strings.RwxMissingExecutable : Strings.ThisFolderDoesNotContainGame;
            FluentDialogs.ShowInfo(_window, Strings.ExtensionsImport, message, Strings.CommonClose);
            return;
        }

        if (!string.IsNullOrWhiteSpace(customDirectory))
        {
            if (!LauncherSettings.SameDirectory(game.CustomExtensionDirectory, customDirectory))
            {
                FluentDialogs.ShowInfo(_window, Strings.ExtensionsImport, Strings.CustomExtensionDirectory,
                    Strings.CommonClose);
                return;
            }
            if (!GameInstaller.HasRwmlEngine(gameDirectory))
            {
                FluentDialogs.ShowInfo(_window, Strings.ExtensionsImport, Strings.RwmlEngineRequiredForExtensions,
                    Strings.CommonClose);
                return;
            }

            section.Expander.IsExpanded = true;
            section.Expander.BringIntoView();
            await section.VisibleExtensions.ImportFilesAsync(archives);
            return;
        }

        await ImportIntoGameAsync(archives, gameDirectory, section);
    }

    private async Task ImportIntoGameAsync(string[] archives, string gameDirectory, GameSection section)
    {
        section.Expander.IsExpanded = true;
        section.Expander.BringIntoView();
        if (!GameInstaller.HasRwmlEngine(gameDirectory))
        {
            FluentDialogs.ShowInfo(_window, Strings.ExtensionsImport, Strings.RwmlEngineRequiredForExtensions,
                Strings.CommonClose);
            return;
        }

        await section.Local.ImportFilesAsync(archives);
    }

    internal async Task LoadSectionsAsync()
    {
        await _sectionsLoad.WaitAsync();
        try { await LoadSectionsCoreAsync(); }
        finally { _sectionsLoad.Release(); }
    }

    private async Task LoadSectionsCoreAsync()
    {
        if (IsImporting) return;
        var snapshot = await Task.Run(() =>
        {
            var settings = LauncherSettings.Load();
            var games = settings.OrderedGames().Select(profile =>
                (Profile: profile, Available: GameLocator.IsSupportedDirectory(profile.Directory))).ToArray();
            return (Settings: settings, Games: games);
        });
        if (IsImporting) return;

        var loaded = await Task.WhenAll(snapshot.Games.Select(async item =>
        {
            LauncherSession? session = null;
            string? error = null;
            if (item.Available)
            {
                try { session = await _window.GetGameSessionAsync(item.Profile); }
                catch (Exception failure) { error = failure.Message; }
            }
            return (item.Profile, Session: session, Error: error);
        }));
        if (IsImporting) return;
        var settings = snapshot.Settings;
        var preferred = settings.DefaultGame;
        var defaultChanged = !string.Equals(_defaultGameDirectory, preferred?.Directory, StringComparison.OrdinalIgnoreCase);
        _defaultGameDirectory = preferred?.Directory;
        foreach (var directory in _games.Keys.Where(directory => settings.FindGame(directory) is null).ToArray())
            _games.Remove(directory);
        Sections.Children.Clear();
        foreach (var (profile, session, error) in loaded)
        {
            var isDefault = profile == preferred;
            if (session is null)
            {
                var missing = new TextBlock
                {
                    Text = error ?? (profile.IsRwx ? Strings.RwxMissingExecutable : Strings.ThisFolderDoesNotContainGame),
                    TextWrapping = TextWrapping.Wrap,
                };
                Sections.Children.Add(MakeSection(profile.Name, missing, isDefault));
                continue;
            }

            var localLibrary = session.LocalManagementLibrary();
            if (!_games.TryGetValue(profile.Directory, out var game) || !string.Equals(game.ReferenceDirectory, profile.ExtensionDirectoryOverride, StringComparison.OrdinalIgnoreCase)
                || !LauncherSettings.SameDirectory(game.LocalDirectory, localLibrary.Directory))
            {
                var local = new InstalledExtensionsView(session, _window, library: localLibrary);
                var custom = !string.IsNullOrWhiteSpace(profile.CustomExtensionDirectory);
                var displayed = profile.ExtensionDirectoryOverride is not null
                    ? new InstalledExtensionsView(session, _window, library: session.LibraryFor(profile), reference: true, allowImport: custom)
                    : local;
                var notice = new TextBlock
                {
                    Text = Strings.RwmlEngineRequiredForExtensions,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8),
                };
                notice.SetResourceReference(FrameworkElement.StyleProperty, "Muted");
                var content = new StackPanel();
                content.Children.Add(notice);
                content.Children.Add(displayed);
                var expander = MakeSection(profile.Name, content, isDefault, displayed.RefreshInstalled);
                game = new GameSection(expander, local, displayed, notice, profile.UseGlobalExtensions, profile.ExtensionDirectoryOverride, localLibrary.Directory);
                _games[profile.Directory] = game;
            }

            if (game.Expander.Header is TextBlock heading) heading.Text = profile.Name;
            var installed = session.HasRwmlEngine;
            game.VisibleExtensions.IsEnabled = installed;
            game.EngineNotice.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
            if (defaultChanged) game.Expander.IsExpanded = isDefault;
            Sections.Children.Add(game.Expander);
            if (game.Expander.IsExpanded) game.VisibleExtensions.RefreshInstalled();
        }

        if (defaultChanged) _globalSection.IsExpanded = false;
        Sections.Children.Insert(preferred is null ? 0 : 1, _globalSection);
        if (_globalSection.IsExpanded) _global.RefreshInstalled();
    }

    private static CardExpander MakeSection(string title, UIElement content, bool expanded, Action? refresh = null)
    {
        var heading = new TextBlock { Text = title };
        heading.SetResourceReference(FrameworkElement.StyleProperty, "BodyStrong");
        var section = new CardExpander
        {
            Header = heading,
            Content = content,
            IsExpanded = expanded,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 8),
        };
        if (refresh is not null)
            section.Expanded += (_, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, section)) refresh();
            };
        return section;
    }

    private sealed record GameSection(CardExpander Expander, InstalledExtensionsView Local,
        InstalledExtensionsView VisibleExtensions, TextBlock EngineNotice, bool UsesGlobal, string? ReferenceDirectory, string LocalDirectory);
}
