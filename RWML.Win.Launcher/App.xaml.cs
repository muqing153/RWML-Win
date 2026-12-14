using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;

using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher;

public partial class App : Application
{
    private LauncherSession? _session;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        try
        {
            _session = LauncherSession.Create(e.Args);

            if (_session.NoLauncherMode)
            {
                // --rwml-no-launcher: start the game without the WPF window. Explicit shutdown mode
                // keeps this window-less process alive until the game exits, preserving the Steam
                // session exactly like the windowed flow does.
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _ = RunHeadlessAsync();
                return;
            }

            // Steam starts the wrapper as the game executable. Always show the launcher page
            // first so the user reviews extensions and starts the game explicitly; after staging
            // completes the window hides and this process stays alive for the Steam session.
            var window = new MainWindow(_session);
            MainWindow = window;
            window.Show();
        }
        catch (OperationCanceledException)
        {
            Shutdown(0);
        }
        catch (Exception failure)
        {
            ShowError(null, failure.Message);
            _session?.Dispose();
            _session = null;
            Shutdown(2);
        }
    }

    private async Task RunHeadlessAsync()
    {
        int exitCode;
        try
        {
            exitCode = await HeadlessLaunch.RunAsync(_session!);
        }
        catch (Exception failure)
        {
            Report(failure);
            exitCode = 2;
        }

        Shutdown(exitCode);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _session?.Dispose();
        _session = null;
        base.OnExit(e);
    }

    private void ShowError(Window? owner, string message)
    {
        var close = _session?.Text.M("common.close") ?? "关闭";
        try
        {
            FluentDialogs.ShowInfo(owner, "RWML", message, close);
        }
        catch (Exception)
        {
            // Never let the error dialog itself take down the dispatcher.
            MessageBox.Show(message, "RWML", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Report(e.Exception);
        e.Handled = true;
        ShowError(MainWindow, e.Exception.Message);
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Report(e.ExceptionObject as Exception);
    }

    private void Report(Exception? failure)
    {
        if (failure is null)
        {
            return;
        }

        try
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RWML-Win");
            Directory.CreateDirectory(root);
            File.AppendAllText(Path.Combine(root, "launcher-error.log"),
                "[" + DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture) + "] "
                + failure + Environment.NewLine);
        }
        catch (Exception)
        {
            // Reporting must never mask the original failure.
        }
    }
}