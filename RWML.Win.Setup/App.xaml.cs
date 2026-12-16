using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Setup;
using Rwml.Win.Setup.Services;
#if SETUP_INSTALL_DESKTOP_RUNTIME
using Rwml.Win.Setup.Dialogs;
#endif

namespace Rwml.Win.Setup;

public partial class App : Application
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        SetupOptions options;
        try
        {
            options = SetupOptions.Parse(e.Args);
        }
        catch (Exception failure)
        {
            AttachConsole(AttachParentProcess);
            Console.WriteLine(failure.Message);
            Environment.ExitCode = 1;
            Shutdown(1);
            return;
        }

        if (options.Mode != SetupMode.Ui)
        {
            AttachConsole(AttachParentProcess);
            var code = RunConsole(options);
            // WPF's generated entry point is void, so Shutdown's code is not returned to the
            // shell. Environment.ExitCode is what the process actually reports.
            Environment.ExitCode = code;
            Shutdown(code);
            return;
        }

#if SETUP_INSTALL_DESKTOP_RUNTIME
        if (!DesktopRuntimeInstaller.IsInstalled())
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (new DesktopRuntimeWindow().ShowDialog() != true)
            {
                Shutdown(1);
                return;
            }
        }
#endif

        var window = new SetupWindow();
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        window.Show();
    }

    private static int RunConsole(SetupOptions options)
    {
        try
        {
            switch (options.Mode)
            {
                case SetupMode.Detect:
                {
                    var detected = GameLocator.Detect();
                    if (detected is null)
                    {
                        Console.WriteLine("not found");
                        return 2;
                    }

                    Console.WriteLine(detected);
                    return 0;
                }

                case SetupMode.Install:
                {
                    if (!SetupService.HasPayload())
                    {
                        Console.WriteLine("此安装程序未内置启动器载荷，请使用官方发布的安装包。");
                        return 1;
                    }

                    var directory = ResolveConsoleDirectory(options.Directory);

                    if (options.Payload == PayloadMode.Local
                        && (string.IsNullOrWhiteSpace(options.Jar) || !File.Exists(options.Jar)))
                    {
                        Console.WriteLine("找不到 --jar 指定的 game-lib.jar。");
                        return 1;
                    }

                    var outcome = SetupCommand.InstallAsync(options, directory, null,
                        Console.WriteLine).GetAwaiter().GetResult();
                    Console.WriteLine(outcome.Engine.AlreadyCurrent && !outcome.Repaired
                        ? "unchanged"
                        : "installed");
                    Console.WriteLine("RWML for Windows " + outcome.LauncherVersion
                                      + " (engine " + outcome.Engine.Version + ") → " + directory);
                    return 0;
                }

                case SetupMode.Repair:
                {
                    if (!SetupService.HasPayload())
                    {
                        Console.WriteLine("此安装程序未内置启动器载荷，请使用官方发布的安装包。");
                        return 1;
                    }

                    var directory = ResolveConsoleDirectory(options.Directory);
                    SetupCommand.Repair(directory, Console.WriteLine);
                    Console.WriteLine("repaired");
                    return 0;
                }

                case SetupMode.Restore:
                {
                    var directory = ResolveConsoleDirectory(options.Directory);
                    var complete = SetupCommand.Restore(directory, Console.WriteLine);
                    Console.WriteLine(complete ? "restored" : "incomplete");
                    return 0;
                }

                default:
                    Console.WriteLine(SetupOptions.HelpText);
                    return 0;
            }
        }
        catch (SetupLocationException failure)
        {
            Console.WriteLine(failure.Message);
            return 2;
        }
        catch (Exception failure)
        {
            Console.WriteLine(failure.Message);
            return 1;
        }
    }

    /// <summary>
    /// Mirrors the original installer: an explicit directory is used as given, otherwise the
    /// game is detected. Validation happens in the install pipeline, so failures exit with 1
    /// while a missing location exits with 2.
    /// </summary>
    private static string ResolveConsoleDirectory(string? directory)
    {
        if (!string.IsNullOrWhiteSpace(directory))
        {
            return Path.GetFullPath(directory.Trim('"'));
        }

        return GameLocator.Detect()
               ?? throw new SetupLocationException("未找到游戏目录，请使用 --dir 指定。");
    }
}
