using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Rwml.Win.Core.Game;

namespace Rwml.Win.Core.Launch;

public sealed class GameAlreadyRunningException() : InvalidOperationException("Rusted Warfare is already running.");

internal static class GameInstance
{
    // Use handle lifetime, not thread ownership. Preparation and exit run on different threads.
    public static Mutex Reserve()
    {
        var handle = new Mutex(false, @"Local\RWML.Win.Game.v1", out var created);
        if (created) return handle;
        handle.Dispose();
        throw new GameAlreadyRunningException();
    }

    public static void CheckExisting(Action<string>? log)
    {
        using var current = Process.GetCurrentProcess();
        foreach (var name in new[] { "Rusted Warfare", "Rusted Warfare - 64",
                     "Rusted Warfare.exe", "Rusted Warfare - 64.exe",
                     GameLocator.ExecutableBackup, GameLocator.MaximumExecutableBackup })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.Id == current.Id || process.SessionId != current.SessionId) continue;
                        if (!SetupService.IsWrapper(process.MainModule?.FileName))
                            throw new GameAlreadyRunningException();
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
                        || ex is InvalidOperationException and not GameAlreadyRunningException)
                    {
                        log?.Invoke("Game process check: " + ex.Message);
                    }
                }
            }
        }

        // A game started by an older launcher can be hosted by an unrelated system JDK.
        try
        {
            using var search = new ManagementObjectSearcher(
                $"SELECT CommandLine FROM Win32_Process WHERE SessionId={current.SessionId} " +
                "AND (Name='java.exe' OR Name='javaw.exe')");
            using var results = search.Get();
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    if (item["CommandLine"] is string command && IsGameCommand(command))
                        throw new GameAlreadyRunningException();
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            log?.Invoke("External Java process check unavailable: " + ex.Message);
            foreach (var name in new[] { "java", "javaw" })
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    using (process)
                    {
                        try
                        {
                            if (process.SessionId == current.SessionId &&
                                process.MainWindowTitle.StartsWith("Rusted Warfare", StringComparison.OrdinalIgnoreCase))
                                throw new GameAlreadyRunningException();
                        }
                        catch (InvalidOperationException failure) when (failure is not GameAlreadyRunningException)
                        {
                            // Exited during enumeration.
                        }
                    }
                }
            }
        }
    }

    internal static bool IsGameCommand(string command) =>
        command.Split([' ', '\t', '"'], StringSplitOptions.RemoveEmptyEntries)
            .Any(token => token is "com.corrodinggames.rts.java.Main" or "com.corrodinggames.rts.java.MainLauncher")
        || (command.Contains(" -jar ", StringComparison.OrdinalIgnoreCase)
            && command.Contains("game-lib.jar", StringComparison.OrdinalIgnoreCase));
}
