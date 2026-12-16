using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Localization;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages.Launch;

public partial class LaunchLibraryPage : UserControl
{
    private readonly MainWindow _window;
    private readonly Dictionary<string, LaunchPage> _cards = new(StringComparer.OrdinalIgnoreCase);

    public LaunchLibraryPage(LauncherSession session, MainWindow window)
    {
        _window = window;
        InitializeComponent();
        ShowGames(session.SessionMode ? session.GameDirectory : LauncherSettings.Load().DefaultGame?.Directory);
    }

    internal bool IsActive => _cards.Values.Any(card => card.IsActive);
    internal bool IsRunning => _cards.Values.Any(card => card.IsRunning);

    internal void UpdateStartAvailability()
    {
        foreach (var card in _cards.Values) card.UpdateStartAvailability();
    }

    internal void ShowGames(string? expanded = null)
    {
        var settings = LauncherSettings.Load();
        var defaultGame = settings.DefaultGame;
        GameCards.Children.Clear();
        foreach (var game in settings.OrderedGames())
        {
            if (!GameLocator.IsGameDirectory(game.Directory))
            {
                AddUnavailableCard(game, Strings.ThisFolderDoesNotContainGame);
                continue;
            }

            if (!_cards.TryGetValue(game.Directory, out var card))
            {
                try
                {
                    card = new LaunchPage(_window.GetGameSession(game), _window, this);
                    _cards.Add(game.Directory, card);
                }
                catch (Exception failure)
                {
                    AddUnavailableCard(game, failure.Message);
                    continue;
                }
            }

            card.SetDefaultState(game == defaultGame);
            if (LauncherSettings.SameDirectory(expanded, game.Directory)) card.Expand();
            GameCards.Children.Add(card);
        }

        UpdateStartAvailability();
        var empty = settings.Games.Count == 0;
        EmptyAddButton.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        GameListScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddUnavailableCard(GameProfile game, string message)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        var remove = new Wpf.Ui.Controls.Button
        {
            Content = Strings.RemoveGame,
            Margin = new Thickness(0, 8, 0, 0),
        };
        remove.Click += async (_, _) => await RemoveGameAsync(game.Directory);
        content.Children.Add(remove);
        GameCards.Children.Add(new Wpf.Ui.Controls.CardExpander
        {
            Header = game.Name,
            Content = content,
            Margin = new Thickness(0, 0, 0, 8),
        });
    }

    internal async Task RemoveGameAsync(string directory)
    {
        if (_cards.GetValueOrDefault(directory) is { CanRemove: false }) return;
        try
        {
            var game = LauncherSettings.Load().FindGame(directory);
            if (game is null || !await FluentDialogs.ConfirmAsync(_window, Strings.RemoveGame,
                string.Format(Strings.RemoveGameConfirm, game.Name),
                Strings.ExtensionsRemove, Strings.CommonCancel, danger: true))
                return;

            if (_cards.GetValueOrDefault(directory) is { CanRemove: false }) return;
            var settings = LauncherSettings.Load();
            game = settings.FindGame(directory);
            if (game is null) return;

            if (LauncherSettings.SameDirectory(settings.GameDirectory, game.Directory))
                settings.GameDirectory = null;
            settings.Games.Remove(game);
            settings.Save();
            _cards.Remove(directory);
            ShowGames();
            _window.RefreshExtensionSections();
        }
        catch (Exception failure)
        {
            FluentDialogs.ShowInfo(_window, Strings.CommonError, failure.Message, Strings.CommonClose);
        }
    }

    private void AddGameClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Strings.SelectTheRustedWarfareGameFolder };
        if (dialog.ShowDialog(_window) != true) return;

        try
        {
            var path = Path.TrimEndingDirectorySeparator(dialog.FolderName);
            if (!GameLocator.IsGameDirectory(path))
                throw new ArgumentException(Strings.ThisFolderDoesNotContainGame);

            var settings = LauncherSettings.Load();
            if (settings.FindGame(path) is not null) throw new ArgumentException(Strings.GameFolderDuplicate);

            var folderName = Path.GetFileName(path);
            var baseName = string.IsNullOrWhiteSpace(folderName) ? GameLocator.FolderName : folderName;
            var name = baseName;
            for (var suffix = 2; settings.Games.Any(game =>
                     game.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); suffix++)
                name = $"{baseName} ({suffix})";

            settings.Games.Add(new GameProfile(name, path));
            settings.Save();
            ShowGames(path);
        }
        catch (Exception failure)
        {
            FluentDialogs.ShowInfo(_window, Strings.CommonError, failure.Message, Strings.CommonClose);
        }
    }
}
