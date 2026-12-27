using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Rwml.Win.Core.Game;

namespace Rwml.Win.Core.Launch;

public sealed class GameAlreadyRunningException() : InvalidOperationException("Rusted Warfare is already running.");

internal static class GameInstance
{
    private const string ActiveGames = @"Local\RWML.Win.Game.v1";
    private const string Updating = @"Local\RWML.Win.GameUpdate.v1";

    // Use handle lifetime, not thread ownership. Preparation and exit run on different threads.
    public static IDisposable Reserve(string directory)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(directory).ToUpperInvariant())));
        var game = new Mutex(false, ActiveGames + "." + key, out var created);
        if (!created)
        {
            game.Dispose();
            throw new GameAlreadyRunningException();
        }

        Mutex? active = null;
        try
        {
            // All active directories share this presence marker for installer and updater checks.
            active = new Mutex(false, ActiveGames);
            if (Mutex.TryOpenExisting(Updating, out var update))
            {
                update.Dispose();
                throw new InvalidOperationException("RWML-Win is being updated.");
            }
            return new Reservation(game, active);
        }
        catch
        {
            active?.Dispose();
            game.Dispose();
            throw;
        }
    }

    private sealed class Reservation(Mutex game, Mutex active) : IDisposable
    {
        public void Dispose()
        {
            game.Dispose();
            active.Dispose();
        }
    }

    private static string Normalize(string directory) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));

    public static void CheckExisting(string directory, Action<string>? log)
    {
        directory = Normalize(directory);
        using var current = Process.GetCurrentProcess();
        foreach (var name in new[] { RwxGame.Executable[..^4], "Rusted Warfare", "Rusted Warfare - 64",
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
                        var executable = process.MainModule?.FileName;
                        if (executable is not null && !SetupService.IsWrapper(executable)
                            && Path.GetDirectoryName(executable)?.Equals(directory, StringComparison.OrdinalIgnoreCase) == true)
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
                    if (item["CommandLine"] is string command && IsGameCommand(command, directory))
                        throw new GameAlreadyRunningException();
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            log?.Invoke("External Java process check unavailable: " + ex.Message);
        }
    }

    internal static bool IsGameCommand(string command, string directory)
    {
        var arguments = Regex.Matches(command, """(?:[^\s"]|"[^"]*")+""")
            .Select(match => match.Value.Replace("\"", "")).ToArray();
        var gameJar = GameInstaller.EnginePath(Normalize(directory));
        for (var index = 1; index + 1 < arguments.Length; index++)
        {
            var option = arguments[index];
            var value = arguments[index + 1];
            if (option == "-jar")
                return MatchesJar(value, gameJar);
            if (option is "-cp" or "-classpath" or "--class-path"
                && arguments.Skip(index + 2).Any(argument =>
                    argument is "RwxMain" or "com.corrodinggames.rts.java.Main" or "com.corrodinggames.rts.java.MainLauncher"))
                return value.Split(Path.PathSeparator).Any(path => MatchesJar(path, gameJar));
        }
        return false;
    }

    private static bool MatchesJar(string path, string gameJar)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && Path.GetFullPath(path).Equals(gameJar, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
