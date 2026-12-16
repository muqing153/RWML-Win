using Rwml.Win.Launcher.Localization;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;

using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Pages;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher;

public partial class App : Application
{
    internal const string InstallSystemJavaArgument = "--rwml-install-system-java";
    private LauncherSession? _session;
    private EventWaitHandle? _activation;
    private RegisteredWaitHandle? _listener;

    private bool AcquireInstance()
    {
        // Folder changes spawn the replacement just before this instance exits.
        if (int.TryParse(Environment.GetEnvironmentVariable("RWML_RESTART_PARENT"), out var pid))
        {
            Environment.SetEnvironmentVariable("RWML_RESTART_PARENT", null);
            try
            {
                using var parent = System.Diagnostics.Process.GetProcessById(pid);
                parent.WaitForExit(5000);
            }
            catch (ArgumentException) { } // Already exited.
        }

        _activation = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\RWML.Win.Launcher.Activate.v1", out var first);
        if (!first)
        {
            _activation.Set();
            return false;
        }
        return true;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        try
        {
            if (e.Args is [InstallSystemJavaArgument])
            {
                try
                {
                    await JavaRuntime.InstallSystemAsync();
                    Shutdown(0);
                }
                catch (Exception failure)
                {
                    MessageBox.Show(failure.Message, "RWML · Java");
                    Shutdown(1);
                }
                return;
            }

            if (e.Args is [GlobalExtensionInstall.Argument, var index, var id, var version])
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    await GlobalExtensionInstall.InstallAsync(new Uri(index), id, version);
                    Shutdown(0);
                }
                catch (Exception failure)
                {
                    MessageBox.Show(failure.Message, "RWML Win");
                    Shutdown(1);
                }
                return;
            }

            if (e.Args is [GlobalExtensionInstall.ArchiveArgument, var action, var archive])
            {
                try
                {
                    try
                    {
                        GlobalExtensionInstall.ManageArchive(action, archive);
                    }
                    catch (IOException failure) when (action == "import" && ExtensionsPage.LooksLikeConflict(failure.Message))
                    {
                        if (MessageBox.Show(Strings.ExtensionsReplaceConfirm, Strings.ExtensionsReplace,
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                        {
                            Shutdown(0);
                            return;
                        }
                        GlobalExtensionInstall.ManageArchive("replace", archive);
                    }
                    Shutdown(0);
                }
                catch (Exception failure)
                {
                    MessageBox.Show(failure.Message, "RWML Win");
                    Shutdown(1);
                }
                return;
            }

            if (!AcquireInstance())
            {
                Shutdown(0);
                return;
            }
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
            _listener = ThreadPool.RegisterWaitForSingleObject(_activation!, (_, _) =>
                Dispatcher.BeginInvoke(() =>
                {
                    if (Dispatcher.HasShutdownStarted) return;
                    if (!window.IsVisible) window.Show();
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                }), null, Timeout.Infinite, false);

            if (_session.StartupArchives.Length > 0)
            {
                await window.ImportExtensionArchivesAsync(_session.StartupArchives);
            }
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
        _listener?.Unregister(null);
        _activation?.Dispose();
        base.OnExit(e);
    }

    private void ShowError(Window? owner, string message)
    {
        var close = Strings.CommonClose;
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
