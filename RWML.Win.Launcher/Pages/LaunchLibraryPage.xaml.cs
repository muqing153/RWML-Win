using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Localization;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages;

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
                GameCards.Children.Add(new Wpf.Ui.Controls.CardExpander
                {
                    Header = game.Name,
                    Content = Strings.ThisFolderDoesNotContainGame,
                    Margin = new Thickness(0, 0, 0, 8),
                });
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
                    GameCards.Children.Add(new TextBlock { Text = game.Name + " · " + failure.Message, TextWrapping = TextWrapping.Wrap });
                    continue;
                }
            }

            card.SetDefaultState(game == defaultGame);
            if (LauncherSettings.SameDirectory(expanded, game.Directory)) card.Expand();
            GameCards.Children.Add(card);
        }

        UpdateStartAvailability();
        EmptyGames.Visibility = settings.Games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddGameClick(object sender, RoutedEventArgs e)
    {
        AddGameStatus.Text = string.Empty;
        if (AddGamePanel.Visibility != Visibility.Visible)
        {
            NewGameName.Clear();
            NewGamePath.Text = _cards.Count > 0 ? string.Empty : GameLocator.Detect() ?? string.Empty;
            AddGamePanel.Visibility = Visibility.Visible;
        }
        NewGameName.Focus();
    }

    private void CancelAddGameClick(object sender, RoutedEventArgs e) =>
        AddGamePanel.Visibility = Visibility.Collapsed;

    private void BrowseGameClick(object sender, RoutedEventArgs e) =>
        BrowseFolder(NewGamePath, Strings.SelectTheRustedWarfareGameFolder);

    private void BrowseFolder(TextBox field, string title)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title };
        if (Directory.Exists(field.Text)) dialog.InitialDirectory = field.Text;
        if (dialog.ShowDialog(_window) == true) field.Text = dialog.FolderName;
    }

    private void SaveGameClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = LauncherSettings.Load();
            var name = NewGameName.Text.Trim();
            if (name.Length == 0) throw new ArgumentException(Strings.GameNameRequired);
            if (settings.Games.Any(game => game.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(Strings.GameNameDuplicate);

            var path = NewGamePath.Text.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path) || !GameLocator.IsGameDirectory(path))
                throw new ArgumentException(Strings.ThisFolderDoesNotContainGame);
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (settings.FindGame(path) is not null) throw new ArgumentException(Strings.GameFolderDuplicate);

            var game = new GameProfile(name, path);
            settings.Games.Add(game);
            settings.GameDirectory ??= path;
            settings.Save();
            AddGamePanel.Visibility = Visibility.Collapsed;
            ShowGames(path);
            _window.UpdateGameLabel();
        }
        catch (Exception failure)
        {
            AddGamePanel.Visibility = Visibility.Visible;
            AddGameStatus.Text = failure.Message;
        }
    }

}
