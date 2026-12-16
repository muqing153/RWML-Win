using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Localization;
using Rwml.Win.Launcher.Services;
using CardExpander = Wpf.Ui.Controls.CardExpander;

namespace Rwml.Win.Launcher.Pages;

public partial class ExtensionManagerPage : UserControl
{
    private readonly MainWindow _window;
    private readonly Dictionary<string, GameSection> _games = new(StringComparer.OrdinalIgnoreCase);
    private readonly ExtensionsPage _global;
    private readonly CardExpander _globalSection;

    public ExtensionManagerPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        var library = LauncherSession.CreateLibrary(LauncherSettings.GlobalExtensionDirectory, LauncherSettings.DataRoot);
        _global = new ExtensionsPage(window.Session, window, library: library, global: true);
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
        var game = LauncherSettings.Load().DefaultGame;
        if (game is null || !_games.TryGetValue(game.Directory, out var section))
        {
            FluentDialogs.ShowInfo(_window, Strings.ExtensionsImport, Strings.AddGameHint, Strings.CommonClose);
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
                var local = new ExtensionsPage(session, _window, library: localLibrary);
                var content = new StackPanel();
                ExtensionsPage? reference = null;
                if (profile.UseGlobalExtensions)
                {
                    reference = new ExtensionsPage(session, _window, library: session.GlobalReference, reference: true);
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
        var section = new CardExpander
        {
            Header = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold },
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

    private sealed record GameSection(CardExpander Expander, ExtensionsPage Local,
        ExtensionsPage? Reference, bool UsesGlobal, string LocalDirectory);
}
