using System.Windows;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace Rwml.Win.Installer.Dialogs;

internal static class InstallerDialogs
{
    public static async Task ShowInfoAsync(Window owner, string title, string message, string close)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = CreateMessage(message),
            CloseButtonText = close,
            DefaultButton = ContentDialogButton.Close,
        };
        await ShowAsync(owner, dialog);
    }

    public static async Task<bool> ConfirmAsync(
        Window owner, string title, string message, string confirm, string cancel, bool danger = false)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = CreateMessage(message),
            PrimaryButtonText = confirm,
            CloseButtonText = cancel,
            DefaultButton = ContentDialogButton.Close,
        };
        if (danger)
            dialog.PrimaryButtonAppearance = ControlAppearance.Danger;

        return await ShowAsync(owner, dialog) == ContentDialogResult.Primary;
    }

    private static TextBlock CreateMessage(string message) => new()
    {
        Text = message,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 13,
        LineHeight = 20,
        Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("TextFillColorSecondaryBrush"),
    };

    private static async Task<ContentDialogResult> ShowAsync(Window owner, ContentDialog dialog)
    {
        dialog.SetResourceReference(System.Windows.Controls.Control.FontFamilyProperty, "AppTextFont");
        var service = new ContentDialogService();
        if (owner.IsVisible && ContentDialogHost.GetForWindow(owner) is { } host)
        {
            service.SetDialogHost(host);
            return await service.ShowAsync(dialog, CancellationToken.None);
        }

        return ContentDialogResult.None;
    }
}