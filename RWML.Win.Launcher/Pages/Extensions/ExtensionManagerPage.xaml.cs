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

    public ExtensionManagerPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        var library = LauncherSession.CreateLibrary(LauncherSettings.GlobalExtensionDirectory, LauncherSettings.DataRoot);
        _global = new InstalledExtensionsView(window.Session, window, library: library, global: true);
        _globalSection = MakeSection(Strings.GlobalExtensions, _global, expanded: true, refresh: _global.RefreshInstalled);
        _global.ArchivesChanged += (_, _) =>
        {
            foreach (var section in _games.Values) section.Reference?.RefreshInstalled();
        };
        Loaded += (_, _) => LoadSections();
        LoadSections();
    }

    internal bool IsImporting => _global.IsImporting || _games.Values.Any(game => game.Local.IsImporting);

    internal async Task ImportFilesAsync(string[] archives)
    {
        if (IsImporting) return;
        LoadSections();
        var settings = LauncherSettings.Load();
        var game = settings.DefaultGame;
        if (game is null || !_games.TryGetValue(game.Directory, out var section))
        {
            var message = settings.Games.Count == 0 ? Strings.AddGameHint
                : game is null ? Strings.ChooseDefaultGameBeforeImport : Strings.ThisFolderDoesNotContainGame;
            FluentDialogs.ShowInfo(_window, Strings.ExtensionsImport, message, Strings.CommonClose);
            return;
        }

        section.Expander.IsExpanded = true;
        section.Expander.BringIntoView();
        await section.Local.ImportFilesAsync(archives);
    }

    internal void LoadSections()
    {
        if (IsImporting) return;
        var settings = LauncherSettings.Load();
        var preferred = settings.DefaultGame;
        foreach (var directory in _games.Keys.Where(directory => settings.FindGame(directory) is null).ToArray())
            _games.Remove(directory);
        Sections.Children.Clear();
        Sections.Children.Add(_globalSection);
        if (_globalSection.IsExpanded) _global.RefreshInstalled();
        foreach (var profile in settings.OrderedGames())
        {
            if (!GameLocator.IsGameDirectory(profile.Directory))
            {
                var missing = new TextBlock
                {
                    Text = Strings.ThisFolderDoesNotContainGame,
                    TextWrapping = TextWrapping.Wrap,
                };
                Sections.Children.Add(MakeSection(profile.Name, missing, profile == preferred));
                continue;
            }

            var session = _window.GetGameSession(profile);
            var localLibrary = session.LocalManagementLibrary();
            if (!_games.TryGetValue(profile.Directory, out var game) || game.UsesGlobal != profile.UseGlobalExtensions
                || !LauncherSettings.SameDirectory(game.LocalDirectory, localLibrary.Directory))
            {
                var local = new InstalledExtensionsView(session, _window, library: localLibrary);
                var content = new StackPanel();
                InstalledExtensionsView? reference = null;
                if (profile.UseGlobalExtensions)
                {
                    reference = new InstalledExtensionsView(session, _window, library: session.GlobalReference, reference: true);
                    content.Children.Add(new TextBlock { Text = Strings.GlobalExtensions, Margin = new Thickness(0, 0, 0, 8) });
                    content.Children.Add(reference);
                    content.Children.Add(new TextBlock { Text = Strings.LocalExtensions, Margin = new Thickness(0, 16, 0, 8) });
                }

                content.Children.Add(local);
                game = new GameSection(MakeSection(profile.Name, content, profile == preferred, () =>
                {
                    local.RefreshInstalled();
                    reference?.RefreshInstalled();
                }), local, reference, profile.UseGlobalExtensions, localLibrary.Directory);
                _games[profile.Directory] = game;
            }

            if (profile == preferred) game.Expander.IsExpanded = true;
            Sections.Children.Add(game.Expander);
            if (game.Expander.IsExpanded)
            {
                game.Local.RefreshInstalled();
                game.Reference?.RefreshInstalled();
            }
        }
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
        InstalledExtensionsView? Reference, bool UsesGlobal, string LocalDirectory);
}
