using System.Windows;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace Rwml.Win.Launcher.Dialogs;

internal static class FluentDialogs
{
    private static readonly SemaphoreSlim DialogQueue = new(1);

    public static void ShowInfo(Window? owner, string title, string message, string close) =>
        _ = ShowInfoAsync(owner, title, message, close);

    public static async Task ShowInfoAsync(Window? owner, string title, string message, string close)
    {
        try
        {
            await ShowAsync(owner, new ContentDialog
            {
                Title = title,
                Content = CreateMessage(message),
                CloseButtonText = close,
                DefaultButton = ContentDialogButton.Close,
            });
        }
        catch (Exception)
        {
            // A startup error can occur before the application's WPF resources are ready.
            System.Windows.MessageBox.Show(message, title, System.Windows.MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    public static async Task<bool> ConfirmAsync(Window? owner, string title, string message,
        string confirm, string cancel, bool danger = false)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = CreateMessage(message),
            PrimaryButtonText = confirm,
            CloseButtonText = cancel,
            DefaultButton = ContentDialogButton.Close,
        };
        if (danger) dialog.PrimaryButtonAppearance = ControlAppearance.Danger;

        return await ShowAsync(owner, dialog) == ContentDialogResult.Primary;
    }

    internal static async Task<ContentDialogResult> ShowAsync(Window? owner, ContentDialog dialog)
    {
        await DialogQueue.WaitAsync();
        try
        {
            dialog.SetResourceReference(System.Windows.Controls.Control.FontFamilyProperty, "AppTextFont");
            var service = new ContentDialogService();
            var app = Application.Current;
            var window = owner ?? app.MainWindow;
            if (window is { IsVisible: true } && ContentDialogHost.GetForWindow(window) is { } host)
            {
                service.SetDialogHost(host);
                return await service.ShowAsync(dialog, CancellationToken.None);
            }

            return await ShowInTemporaryWindowAsync(app, service, dialog);
        }
        finally
        {
            DialogQueue.Release();
        }
    }

    private static async Task<ContentDialogResult> ShowInTemporaryWindowAsync(Application app,
        ContentDialogService service, ContentDialog dialog)
    {
        var previousWindow = app.MainWindow;
        var previousMode = app.ShutdownMode;
        var host = new ContentDialogHost();
        var content = new System.Windows.Controls.Grid();
        content.Children.Add(host);
        var window = new FluentWindow
        {
            Title = dialog.Title?.ToString() ?? "RWML Win",
            Width = 600,
            Height = 440,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = content,
        };

        using var closed = new CancellationTokenSource();
        window.Closed += (_, _) => closed.Cancel();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            window.Show();
            service.SetDialogHost(host);
            return await service.ShowAsync(dialog, closed.Token);
        }
        catch (OperationCanceledException) when (closed.IsCancellationRequested)
        {
            return ContentDialogResult.None;
        }
        finally
        {
            if (!closed.IsCancellationRequested) window.Close();
            app.MainWindow = previousWindow;
            app.ShutdownMode = previousMode;
        }
    }

    private static System.Windows.Controls.TextBlock CreateMessage(string message) => new()
    {
        Text = message,
        TextWrapping = TextWrapping.Wrap,
    };
}
