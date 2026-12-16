using System;
using System.Threading.Tasks;
using System.Windows;
using Wpf.Ui.Controls;
using UiMessageBox = Wpf.Ui.Controls.MessageBox;
using UiMessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace Rwml.Win.Launcher.Dialogs;

/// <summary>
/// WPF-UI (WinUI 3 style) message box helpers. Replaces the former hand-drawn dialog windows
/// with the framework-provided <see cref="MessageBox"/> control.
/// </summary>
internal static class FluentDialogs
{
    /// <summary>Shows a one-button information message. Fire-and-forget; safe to call from sync code.</summary>
    public static void ShowInfo(Window? owner, string title, string message, string close) =>
        _ = ShowInfoAsync(owner, title, message, close);

    public static async Task ShowInfoAsync(Window? owner, string title, string message, string close)
    {
        try
        {
            var box = new UiMessageBox
            {
                Title = title,
                Content = message,
                CloseButtonText = close,
                Owner = owner ?? Application.Current?.MainWindow,
            };
            box.SetResourceReference(System.Windows.Controls.Control.FontFamilyProperty, "AppTextFont");
            await box.ShowDialogAsync(showAsDialog: true).ConfigureAwait(true);
        }
        catch (Exception)
        {
            // Never let the dialog itself take down the dispatcher.
            System.Windows.MessageBox.Show(message, title, System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        }
    }

    public static async Task<bool> ConfirmAsync(Window? owner, string title, string message,
        string confirm, string cancel, bool danger = false)
    {
        var box = new UiMessageBox
        {
            Title = title,
            Content = message,
            PrimaryButtonText = confirm,
            CloseButtonText = cancel,
            Owner = owner ?? Application.Current?.MainWindow,
        };
        box.SetResourceReference(System.Windows.Controls.Control.FontFamilyProperty, "AppTextFont");
        if (danger)
        {
            box.PrimaryButtonAppearance = ControlAppearance.Danger;
        }

        var result = await box.ShowDialogAsync(showAsDialog: true).ConfigureAwait(true);
        return result == UiMessageBoxResult.Primary;
    }
}