using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;

using Rwml.Win.Core.Launch;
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
            if (_session.SessionMode)
            {
                if (!CanHostSession(_session))
                {
                    // Something needs a decision (a missing executable or a stale extension
                    // version choice); fall through to the normal window.
                    _session.Log("Opening the launcher window before starting the game.");
                }
                else
                {
                    // Steam started the wrapper directly. No window is created: the launcher runs
                    // the game and stays alive so Steam keeps the session, overlay and playtime.
                    ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    var code = RunSession(_session);
                    Shutdown(code);
                    return;
                }
            }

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

    private static bool CanHostSession(LauncherSession session)
    {
        if (session.Library.VersionSelectionRequired)
        {
            session.Log("Automatic start deferred: an extension version must be chosen.");
            return false;
        }

        if (!session.HasGameExecutable)
        {
            session.Log("Automatic start deferred: no game executable was found.");
            return false;
        }


        return true;
    }

    private int RunSession(LauncherSession session)
    {
        try
        {
            return GameSession.Run(session.GameDirectory, session.ForwardedArguments, session.Log);
        }
        catch (Exception failure)
        {
            session.Log("Automatic start failed: " + failure);
            ShowError(MainWindow, failure.Message);
            return 1;
        }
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
