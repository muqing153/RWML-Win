using Rwml.Win.Launcher.Localization;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;

using Rwml.Win.Core.Game;
using Rwml.Win.Core.Launch;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher;

public partial class App : Application
{
    internal const string InstallSystemJavaArgument = "--rwml-install-system-java";
    private LauncherSession? _session;
    private EventWaitHandle? _activation;
    private RegisteredWaitHandle? _listener;

    private bool AcquireInstance(bool steamSession)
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

        var instanceName = steamSession ? @"Local\RWML.Win.Launcher.Steam.Activate.v1"
            : @"Local\RWML.Win.Launcher.Activate.v1";
        _activation = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName, out var first);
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
            if (e.Args is [SteamEntry.RestoreArgument, var directory])
            {
                await Task.Run(() => SetupService.RestoreOriginalEntries(directory));
                Shutdown(0);
                return;
            }

            if (e.Args is [SteamEntry.EditOptionsArgument, var gameDirectory, var account, var steamAction]
                && uint.TryParse(account, NumberStyles.None, CultureInfo.InvariantCulture, out var accountId)
                && steamAction is "enable" or "disable")
            {
                await Task.Run(() => SteamEntry.WriteLaunchOptions(gameDirectory, accountId, steamAction == "enable"));
                Shutdown(0);
                return;
            }

            if (e.Args is [InstallSystemJavaArgument])
            {
                try
                {
                    await JavaRuntime.InstallSystemAsync();
                    Shutdown(0);
                }
                catch (Exception failure)
                {
                    await FluentDialogs.ShowInfoAsync(null, "RWML · Java", failure.Message, Strings.CommonClose);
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
                    await FluentDialogs.ShowInfoAsync(null, "RWML Win", failure.Message, Strings.CommonClose);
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
                    catch (IOException failure) when (action == "import" && GlobalExtensionInstall.LooksLikeArchiveConflict(failure.Message))
                    {
                        if (!await FluentDialogs.ConfirmAsync(null, Strings.ExtensionsReplace, Strings.ExtensionsReplaceConfirm,
                            Strings.ExtensionsReplace, Strings.CommonCancel))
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
                    await FluentDialogs.ShowInfoAsync(null, "RWML Win", failure.Message, Strings.CommonClose);
                    Shutdown(1);
                }
                return;
            }

            SteamEntry.LoadGlobalExtensionPath();
            var steamSession = LauncherSession.SteamLaunched(e.Args)
                && !e.Args.Contains(LaunchService.ManagerFlag, StringComparer.OrdinalIgnoreCase);
            var monitorArgument = e.Args.FirstOrDefault(argument =>
                argument.StartsWith(LaunchService.SteamMonitorPrefix, StringComparison.OrdinalIgnoreCase));
            var steamPlay = steamSession && monitorArgument is null
                && e.Args.Contains(LaunchService.SteamCommandOption, StringComparer.OrdinalIgnoreCase);
            Guid? monitorId = null;
            if (monitorArgument is not null)
            {
                if (!steamSession || !Guid.TryParseExact(monitorArgument[LaunchService.SteamMonitorPrefix.Length..], "N", out var steamMonitorId))
                {
                    Shutdown(2);
                    return;
                }
                monitorId = steamMonitorId;
            }
            else if (!steamPlay && !AcquireInstance(steamSession))
            {
                Shutdown(0);
                return;
            }
            _session = LauncherSession.Create(e.Args);

            if (monitorId is not null || (_session.NoLauncherMode && !steamPlay))
            {
                // --rwml-no-launcher: start the game without the WPF window. Explicit shutdown mode
                // keeps this window-less process alive until the game exits, preserving the Steam
                // session exactly like the windowed flow does.
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _ = RunHeadlessAsync(monitorId);
                return;
            }

            // A direct Steam Play request keeps its launcher process alive until the game exits.
            var window = new MainWindow(_session, steamPlay);
            MainWindow = window;
            window.Show();
            _listener = _activation is null ? null : ThreadPool.RegisterWaitForSingleObject(_activation, (_, _) =>
                Dispatcher.BeginInvoke(() =>
                {
                    if (Dispatcher.HasShutdownStarted) return;
                    if (!window.IsVisible) window.Show();
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                }), null, Timeout.Infinite, false);

            if (steamPlay) await window.StartSteamGameAsync();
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
            await FluentDialogs.ShowInfoAsync(null, "RWML", failure.Message, Strings.CommonClose);
            _session?.Dispose();
            _session = null;
            Shutdown(2);
        }
    }

    private async Task RunHeadlessAsync(Guid? monitorId)
    {
        int exitCode;
        try
        {
            exitCode = monitorId is Guid id
                ? await SteamGameMonitor.RunWorkerAsync(_session!, id)
                : await HeadlessLaunch.RunAsync(_session!);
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

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Report(e.Exception);
        e.Handled = true;
        FluentDialogs.ShowInfo(MainWindow, "RWML", e.Exception.Message, Strings.CommonClose);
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
