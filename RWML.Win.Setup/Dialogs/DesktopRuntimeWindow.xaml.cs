using System.ComponentModel;
using System.Windows;
using Rwml.Win.Setup.Services;

namespace Rwml.Win.Setup.Dialogs;

public partial class DesktopRuntimeWindow : Window
{
    private readonly CancellationTokenSource _downloadCancellation = new();
    private bool _finished;

    public DesktopRuntimeWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_finished)
        {
            e.Cancel = true;
            _downloadCancellation.Cancel();
        }

        base.OnClosing(e);
    }

    private async void InstallRuntime(object sender, RoutedEventArgs e)
    {
        Loaded -= InstallRuntime;
        var progress = new Progress<DesktopRuntimeInstaller.ProgressUpdate>(update =>
        {
            Status.Text = update.Percent is double percent
                ? $"{update.Message} {percent:0}%"
                : update.Message;
            InstallProgress.IsIndeterminate = update.Percent is null;
            InstallProgress.Value = update.Percent ?? 0;
        });
        var installed = false;
        try
        {
            installed = await DesktopRuntimeInstaller.InstallAsync(progress, _downloadCancellation.Token);
            if (!installed)
            {
                MessageBox.Show(this, "Windows 需要重新启动才能完成运行时安装。重启后请重新打开 Setup。",
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (OperationCanceledException) when (_downloadCancellation.IsCancellationRequested)
        {
            // Closing the window cancels the download.
        }
        catch (Exception failure)
        {
            MessageBox.Show(this, $"无法准备 .NET 10 Desktop Runtime。\n\n{failure.Message}",
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _finished = true;
            _downloadCancellation.Dispose();
        }

        DialogResult = installed;
    }
}
