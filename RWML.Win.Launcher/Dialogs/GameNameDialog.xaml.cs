using System.Windows;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace Rwml.Win.Launcher.Dialogs;

public partial class GameNameDialog : ContentDialog
{
    private readonly Func<string, string?> _validate;

    internal GameNameDialog(string title, string initialName, Func<string, string?> validate)
    {
        _validate = validate;
        InitializeComponent();
        Title = title;
        PrimaryButtonText = title;
        GameNameInput.Text = initialName;
        GameNameInput.TextChanged += (_, _) => ValidateName();
        ValidateName();
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            GameNameInput.Focus();
            GameNameInput.SelectAll();
        }));
    }

    internal string GameName => GameNameInput.Text.Trim();

    internal async Task<bool> ShowForWindowAsync(Window owner) =>
        await FluentDialogs.ShowAsync(owner, this) == ContentDialogResult.Primary;

    private void ValidateName()
    {
        var message = _validate(GameName);
        NameInfo.Message = message ?? string.Empty;
        NameInfo.IsOpen = message is not null;
        IsPrimaryButtonEnabled = message is null;
    }
}
