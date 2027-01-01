using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Localization;
using Rwml.Win.Launcher.Services;
using Wpf.Ui.Controls;

namespace Rwml.Win.Launcher.Pages.Extensions;

public partial class ModsPage : UserControl
{
    private readonly MainWindow _window;
    internal bool Busy { get; private set; }

    public ModsPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Loaded += (_, _) => Reload();
    }

    private void GoToGames(object sender, RoutedEventArgs e) => _window.Navigate("launch");
    private void Refresh(object sender, RoutedEventArgs e) => Reload();

    private void Reload()
    {
        var previous = (Games.SelectedItem as GameProfile)?.Directory;
        var profiles = LauncherSettings.Load().OrderedGames().ToArray();
        NoGames.Visibility = profiles.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Library.Visibility = profiles.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Games.SelectionChanged -= GameChanged;
        Games.ItemsSource = profiles;
        Games.SelectedItem = profiles.FirstOrDefault(p => LauncherSettings.SameDirectory(p.Directory, previous))
            ?? profiles.FirstOrDefault();
        Games.SelectionChanged += GameChanged;
        ShowMods();
    }

    private void GameChanged(object sender, SelectionChangedEventArgs e) => ShowMods();

    private void ShowMods()
    {
        Mods.ItemsSource = null;
        if (Games.SelectedItem is not GameProfile game) return;
        ImportButton.IsEnabled = GameLocator.IsSupportedDirectory(game.Directory);
        Hint.Visibility = ImportButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            Status.Text = !ImportButton.IsEnabled ? Strings.ThisFolderDoesNotContainGame : Strings.ModsEmpty;
            if (ImportButton.IsEnabled) Mods.ItemsSource = new GameMods(game.Directory).ListMods();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        Status.Visibility = Mods.HasItems ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task ChangeAsync(GameProfile game, Func<GameMods, List<string>> change, string? errorTitle = null)
    {
        if (Busy) return;
        Busy = true;
        Library.IsEnabled = false;
        try
        {
            if (_window.GameActive) throw new InvalidOperationException(Strings.RustedWarfareIsAlreadyRunningClose);
            var errors = await Task.Run(() => change(new GameMods(game.Directory)));
            if (errors.Count > 0) await FluentDialogs.ShowInfoAsync(_window, errorTitle ?? Strings.ModsTitle,
                string.Join(Environment.NewLine, errors), Strings.CommonClose);
        }
        catch (Exception ex)
        {
            await FluentDialogs.ShowInfoAsync(_window, errorTitle ?? Strings.ModsTitle, ex.Message, Strings.CommonClose);
        }
        finally
        {
            Library.IsEnabled = true;
            Busy = false;
            ShowMods();
        }
    }

    private async void Toggle(object sender, RoutedEventArgs e)
    {
        if (Games.SelectedItem is GameProfile game && sender is ToggleSwitch { DataContext: ModItem item })
            await ChangeAsync(game, library =>
            {
                library.SetEnabled(item.Name, !item.Enabled);
                return [];
            });
    }

    private async void Delete(object sender, RoutedEventArgs e)
    {
        if (Busy || sender is not System.Windows.Controls.MenuItem { DataContext: ModItem item }
            || Games.SelectedItem is not GameProfile game) return;
        if (!await FluentDialogs.ConfirmAsync(_window, Strings.ModsDelete,
                string.Format(Strings.ModsDeleteConfirm, item.Name),
                Strings.ModsDelete, Strings.CommonCancel, danger: true))
            return;
        await ChangeAsync(game, library =>
        {
            library.Delete(item.Name);
            return [];
        }, Strings.ModsDelete);
    }

    private async void Browse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Multiselect = true, Filter = "Rusted Warfare (*.rwmod)|*.rwmod" };
        if (picker.ShowDialog(_window) == true) await ImportAsync(picker.FileNames, true);
    }

    internal async Task ImportAsync(string[] paths, bool useSelection)
    {
        Reload();
        if (Games.SelectedItem is not GameProfile game) return;
        if (!useSelection)
        {
            var target = new System.Windows.Controls.ComboBox
            {
                ItemsSource = Games.ItemsSource, DisplayMemberPath = "Name", SelectedItem = game, MinWidth = 280
            };
            var result = await FluentDialogs.ShowAsync(_window, new ContentDialog
            {
                Title = Strings.ModsTarget, Content = target,
                PrimaryButtonText = Strings.ModsImport, CloseButtonText = Strings.CommonCancel
            });
            if (result != ContentDialogResult.Primary || target.SelectedItem is not GameProfile selected) return;
            Games.SelectedItem = game = selected;
        }
        var conflicts = await Task.Run(() => new GameMods(game.Directory).FindExisting(paths));
        var overwrite = false;
        if (conflicts.Length > 0)
        {
            if (!await FluentDialogs.ConfirmAsync(_window, Strings.ModsOverwrite,
                    string.Format(Strings.ModsOverwriteConfirm, string.Join(Environment.NewLine, conflicts)),
                    Strings.ModsOverwrite, Strings.CommonCancel))
                return;
            overwrite = true;
        }
        await ChangeAsync(game, library => library.Import(paths, overwrite), Strings.ModsImport);
    }
}
