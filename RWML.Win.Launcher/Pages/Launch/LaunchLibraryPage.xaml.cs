using System.IO;
using System.IO.Compression;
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
    private readonly LauncherSession _session;
    private readonly Task _initialLoad;
    private int _gamesRevision;
    private readonly Dictionary<string, LaunchPage> _cards = new(StringComparer.OrdinalIgnoreCase);

    public LaunchLibraryPage(LauncherSession session, MainWindow window)
    {
        _window = window;
        _session = session;
        InitializeComponent();
        _initialLoad = ShowGamesAsync(initial: true);
        Loaded += async (_, _) => await _initialLoad;
    }

    internal bool IsActive => _cards.Values.Any(card => card.IsActive);
    internal bool IsRunning => _cards.Values.Any(card => card.IsRunning);

    internal bool HasOtherActiveGame(LaunchPage current) =>
        _cards.Values.Any(card => card != current && card.IsActive);

    internal async Task StartSteamGameAsync(string directory)
    {
        await _initialLoad;
        var card = _cards.Values.FirstOrDefault(card => !card.IsRwx
            && LauncherSettings.SameDirectory(card.GameDirectory, directory))
            ?? throw new InvalidOperationException(Strings.ThisFolderDoesNotContainGame);
        await card.StartGameAsync();
    }

    internal void UpdateStartAvailability()
    {
        foreach (var card in _cards.Values) card.UpdateStartAvailability();
    }

    private async Task ShowGamesAsync(string? expanded = null, bool initial = false)
    {
        var revision = ++_gamesRevision;
        LoadingGamesMessage.Visibility = Visibility.Visible;
        EmptyGamesMessage.Visibility = Visibility.Collapsed;
        try
        {
            var steamPlay = _window.SteamPlay;
            var snapshot = await Task.Run(() =>
            {
                var settings = LauncherSettings.Load();
                var games = settings.OrderedGames();
                var sessionGame = new GameProfile(GameLocator.FolderName, _session.GameDirectory);
                if (steamPlay)
                    games = [settings.FindGame(_session.GameDirectory) ?? sessionGame];
                else if (_session.SessionMode && _session.HasGame && settings.FindGame(_session.GameDirectory) is null)
                    games = games.Prepend(sessionGame);
                return (settings.DefaultGame, Games: games.Select(game =>
                    (Game: game, Available: GameLocator.IsSupportedDirectory(game.Directory))).ToArray());
            });

            if (initial) expanded = _session.SessionMode ? _session.GameDirectory : snapshot.DefaultGame?.Directory;
            if (revision != _gamesRevision) return;
            var sessions = snapshot.Games.Select(async item =>
            {
                var (game, available) = item;
                if (!available) return (Game: game, Session: (LauncherSession?)null, Error: Strings.ThisFolderDoesNotContainGame);
                try
                {
                    return (Game: game, Session: await _window.GetGameSessionAsync(game), Error: (string?)null);
                }
                catch (Exception failure)
                {
                    return (Game: game, Session: (LauncherSession?)null, Error: failure.Message);
                }
            });
            var loaded = await Task.WhenAll(sessions);
            if (revision != _gamesRevision) return;
            GameCards.Children.Clear();
            foreach (var (game, session, error) in loaded)
            {
                if (session is null)
                {
                    AddUnavailableCard(game, error!);
                    continue;
                }

                if (!_cards.TryGetValue(game.Directory, out var card) || card.IsRwx != game.IsRwx)
                {
                    card = new LaunchPage(session, _window, this, game.IsRwx ? game.Directory : null);
                    _cards[game.Directory] = card;
                }

                card.SetGameHeader(game.Name, game == snapshot.DefaultGame);
                if (LauncherSettings.SameDirectory(expanded, game.Directory)) card.Expand();
                GameCards.Children.Add(card);
            }

            var empty = GameCards.Children.Count == 0;
            EmptyGamesMessage.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            GameListScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            if (revision == _gamesRevision) LoadingGamesMessage.Visibility = Visibility.Collapsed;
        }
    }

    private void AddUnavailableCard(GameProfile game, string message)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        GameCards.Children.Add(new Wpf.Ui.Controls.CardExpander
        {
            Header = game.Name,
            Content = content,
            ContextMenu = CreateGameMenu(game.Directory),
            Margin = new Thickness(0, 0, 0, 8),
        });
    }

    internal ContextMenu CreateGameMenu(string directory)
    {
        var menu = new ContextMenu();
        var setDefault = new MenuItem { Header = Strings.SetDefaultGame };
        var clone = new MenuItem { Header = Strings.CloneGame };
        var rename = new MenuItem { Header = Strings.RenameGame };
        var remove = new MenuItem { Header = Strings.RemoveGame };
        setDefault.Click += async (_, _) => await ToggleDefaultGameAsync(directory);
        clone.Click += async (_, _) => await CloneGameAsync(directory);
        rename.Click += async (_, _) => await EditGameNameAsync(directory, rename: true);
        remove.Click += async (_, _) => await RemoveGameAsync(directory);
        menu.Items.Add(setDefault);
        menu.Items.Add(clone);
        menu.Items.Add(rename);
        menu.Items.Add(remove);
        menu.Opened += (_, _) =>
        {
            var settings = LauncherSettings.Load();
            var added = settings.FindGame(directory) is not null;
            var isDefault = added && LauncherSettings.SameDirectory(settings.DefaultGame?.Directory, directory);
            setDefault.Header = isDefault ? Strings.CancelDefaultGame : Strings.SetDefaultGame;
            setDefault.IsEnabled = added;
            clone.IsEnabled = added && !settings.FindGame(directory)!.IsRwx && CanCloneGame(directory);
            rename.IsEnabled = added;
            remove.IsEnabled = added && CanRemoveGame(directory);
        };
        return menu;
    }

    private bool CanCloneGame(string directory) =>
        _cards.GetValueOrDefault(directory) is not { IsActive: true };

    private async Task CloneGameAsync(string directory)
    {
        var settings = LauncherSettings.Load();
        var source = settings.FindGame(directory);
        if (source is null || source.IsRwx || !CanCloneGame(directory)) return;

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Strings.CloneGameDestination,
            InitialDirectory = Path.GetDirectoryName(source.Directory),
        };
        if (dialog.ShowDialog(_window) != true) return;

        var cloneName = string.Format(Strings.CloneGameDefaultName, source.Name);
        cloneName = MakeSafeFolderName(cloneName);
        var target = NextClonePath(dialog.FolderName, cloneName);
        var displayName = Path.GetFileName(target);
        if (!await FluentDialogs.ConfirmAsync(_window, Strings.CloneGame,
            string.Format(Strings.CloneGameConfirm, source.Name, target),
            Strings.CommonConfirm, Strings.CommonCancel))
            return;

        try
        {
            await Task.Run(() => GameCloneService.Clone(source.Directory, target));
            settings = LauncherSettings.Load();
            settings.Games.Add(new GameProfile(displayName, target, source.JavaHome,
                UseGlobalExtensions: false, IsRwx: false));
            settings.Save();
            await ShowGamesAsync(target);
            _window.RefreshExtensionSections();
        }
        catch (Exception failure)
        {
            await FluentDialogs.ShowInfoAsync(_window, Strings.CommonError, failure.Message, Strings.CommonClose);
        }
    }

    private static string NextClonePath(string parent, string name)
    {
        var path = Path.Combine(parent, name);
        for (var index = 2; Directory.Exists(path) || File.Exists(path); index++)
            path = Path.Combine(parent, name + " " + index);
        return path;
    }

    private static string MakeSafeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(character => invalid.Contains(character) ? '_' : character).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(safe) ? "Game Copy" : safe;
    }

    private async Task ToggleDefaultGameAsync(string directory)
    {
        try
        {
            var settings = LauncherSettings.Load();
            if (settings.FindGame(directory) is not { } game)
                return;

            settings.GameDirectory = LauncherSettings.SameDirectory(settings.DefaultGame?.Directory, game.Directory)
                ? null
                : game.Directory;
            settings.Save();
            await ShowGamesAsync();
            _window.RefreshExtensionSections();
        }
        catch (Exception failure)
        {
            FluentDialogs.ShowInfo(_window, Strings.CommonError, failure.Message, Strings.CommonClose);
        }
    }

    private bool CanRemoveGame(string directory) =>
        _cards.GetValueOrDefault(directory) is not { CanRemove: false };

    private async Task RemoveGameAsync(string directory)
    {
        if (!CanRemoveGame(directory)) return;
        try
        {
            var game = LauncherSettings.Load().FindGame(directory);
            if (game is null || !await FluentDialogs.ConfirmAsync(_window, Strings.RemoveGame,
                string.Format(Strings.RemoveGameConfirm, game.Name),
                Strings.ExtensionsRemove, Strings.CommonCancel, danger: true))
                return;

            if (!CanRemoveGame(directory)) return;
            var settings = LauncherSettings.Load();
            game = settings.FindGame(directory);
            if (game is null) return;

            if (LauncherSettings.SameDirectory(settings.GameDirectory, game.Directory))
                settings.GameDirectory = null;
            settings.Games.Remove(game);
            settings.Save();
            _cards.Remove(directory);
            await ShowGamesAsync();
            _window.RefreshExtensionSections();
        }
        catch (Exception failure)
        {
            FluentDialogs.ShowInfo(_window, Strings.CommonError, failure.Message, Strings.CommonClose);
        }
    }

    private async void AddGameClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Strings.SelectSupportedGameFolder };
        if (dialog.ShowDialog(_window) != true) return;

        await EditGameNameAsync(Path.TrimEndingDirectorySeparator(dialog.FolderName), rename: false);
    }

    private async Task EditGameNameAsync(string directory, bool rename)
    {
        try
        {
            var settings = LauncherSettings.Load();
            var game = settings.FindGame(directory);
            if (rename && game is null) return;
            if (!rename && game is not null) throw new ArgumentException(Strings.GameFolderDuplicate);

            var isRwx = game?.IsRwx ?? (!GameLocator.IsGameDirectory(directory) && IsRwxDirectory(directory));
            if (!rename && !isRwx)
            {
                VerifyGameDirectory(directory);
                if (!await ConfirmOriginalEntriesAsync(directory)) return;
            }

            var title = rename ? Strings.RenameGame : Strings.AddGame;
            var dialog = new GameNameDialog(title, game?.Name ?? (isRwx ? "RWX" : Strings.DefaultAddedGameName),
                name => ValidateGameName(settings, directory, name));
            if (!await dialog.ShowForWindowAsync(_window)) return;

            settings = LauncherSettings.Load();
            var nameError = ValidateGameName(settings, directory, dialog.GameName);
            if (nameError is not null) throw new ArgumentException(nameError);
            game = settings.FindGame(directory);
            if (rename)
            {
                if (game is null || game.Name == dialog.GameName) return;
                settings.Games[settings.Games.IndexOf(game)] = game with { Name = dialog.GameName };
            }
            else
            {
                if (game is not null) throw new ArgumentException(Strings.GameFolderDuplicate);
                if (isRwx)
                {
                    if (!IsRwxDirectory(directory)) throw new InvalidOperationException(Strings.RwxMissingExecutable);
                }
                else
                {
                    VerifyGameDirectory(directory);
                    if (SetupService.ReplacedEntries(directory).Count > 0)
                        throw new InvalidOperationException(Strings.GameEntryRestoreFailed);
                }

                settings.Games.Add(new GameProfile(dialog.GameName, directory, IsRwx: isRwx));
            }

            settings.Save();
            await ShowGamesAsync(rename ? null : directory);
            _window.RefreshExtensionSections();
        }
        catch (Exception failure)
        {
            await FluentDialogs.ShowInfoAsync(_window, Strings.CommonError, failure.Message, Strings.CommonClose);
        }
    }

    private async Task<bool> ConfirmOriginalEntriesAsync(string directory)
    {
        var replaced = SetupService.ReplacedEntries(directory);
        if (replaced.Count == 0) return true;

        var names = string.Join(Environment.NewLine, replaced.Select(Path.GetFileName));
        if (!await FluentDialogs.ConfirmAsync(_window, Strings.GameEntryRestoreTitle,
            string.Format(Strings.GameEntryRestoreConfirmation, names, directory),
            Strings.GameEntryRestoreContinue, Strings.CommonCancel))
            return false;

        await SteamEntry.RestoreOriginalAsync(directory, _window.Session.Log);
        return true;
    }

    private static string? ValidateGameName(LauncherSettings settings, string directory, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Strings.GameNameRequired;
        return settings.Games.Any(game => !LauncherSettings.SameDirectory(game.Directory, directory)
            && game.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ? Strings.GameNameDuplicate : null;
    }

    private static void VerifyGameDirectory(string directory)
    {
        if (!GameLocator.IsGameDirectory(directory))
            throw new InvalidDataException(Strings.UnsupportedGameFolder);
        GameLocator.VerifyInstallation(directory);
        foreach (var folder in new[] { "assets", "res" })
        {
            var path = Path.Combine(directory, folder);
            if (!Directory.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any())
                throw new InvalidDataException(Strings.ThisFolderDoesNotContainGame + " " + folder + "/");
        }

        using var jar = ZipFile.OpenRead(Path.Combine(directory, GameLocator.JarName));
        if (jar.GetEntry("com/corrodinggames/rts/java/Main.class") is not { Length: > 0 })
            throw new InvalidDataException(Strings.ThisFolderDoesNotContainGame);
    }
}
