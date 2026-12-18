using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.Win32;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Launch;
using Rwml.Win.Launcher.Localization;

namespace Rwml.Win.Launcher.Services;

internal static class SteamEntry
{
    internal const string RestoreArgument = "--rwml-restore-game-entry";
    internal const string EditOptionsArgument = "--rwml-edit-steam-options";
    private const string GlobalPathFile = "rwml-steam-global-extensions.txt";

    internal static async Task RestoreOriginalAsync(string directory, Action<string> log)
    {
        try
        {
            await Task.Run(() => SetupService.RestoreOriginalEntries(directory, log));
        }
        catch (UnauthorizedAccessException)
        {
            await RunElevatedAsync(Strings.GameEntryRestoreFailed, RestoreArgument, directory);
        }
    }

    internal static async Task UpdateLaunchOptionsAsync(string steamClient, string directory, bool enable)
    {
        var account = SteamLaunchOptions.ResolveAccount(steamClient);
        if (account == 0) throw new InvalidOperationException(Strings.SteamAccountNotFound);

        using (var apps = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\Apps"))
        {
            foreach (var id in apps?.GetSubKeyNames() ?? [])
            {
                using var app = apps!.OpenSubKey(id);
                if (app?.GetValue("Running") is 1)
                    throw new InvalidOperationException(Strings.SteamAutoGameRunning);
            }
        }

        var options = LaunchOptions(directory);
        var restart = SteamIsRunning();
        try
        {
            if (restart)
            {
                using var request = StartSteam(steamClient, "-shutdown");
                for (var attempt = 0; attempt < 60 && SteamIsRunning(); attempt++)
                    await Task.Delay(500);
                RequireSteamStopped();
            }

            try
            {
                await Task.Run(() => SteamLaunchOptions.Write(steamClient, account, options, enable));
            }
            catch (UnauthorizedAccessException)
            {
                await RunElevatedAsync(Strings.SteamEntryChangeFailed, EditOptionsArgument, directory,
                    account.ToString(CultureInfo.InvariantCulture), enable ? "enable" : "disable");
            }
        }
        finally
        {
            if (restart && !SteamIsRunning())
            {
                using var steam = StartSteam(steamClient);
            }
        }

        for (var attempt = 0; restart && attempt < 16 && SteamLaunchOptions.ActiveAccount() != account; attempt++)
            await Task.Delay(500);
    }

    internal static void WriteLaunchOptions(string directory, uint account, bool enable)
    {
        var client = GameLocator.SteamClientForGame(directory)
            ?? throw new InvalidOperationException(Strings.SteamEntryChangeFailed);
        SteamLaunchOptions.Write(client, account, LaunchOptions(directory), enable);
    }

    private static async Task RunElevatedAsync(string error, params string[] arguments)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException(error);
        var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(App).Assembly.Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new IOException(error);
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException(error);
    }

    internal static void RequireSteamStopped()
    {
        if (SteamIsRunning()) throw new IOException(Strings.SteamAutoExitFailed);
    }

    private static bool SteamIsRunning()
    {
        var processes = Process.GetProcessesByName("steam");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    internal static string LaunchOptions(string directory)
    {
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException(Strings.SteamEntryChangeFailed);
        if (Path.GetFileName(executable) is GameLocator.Executable or GameLocator.MaximumExecutable)
            throw new InvalidOperationException(Strings.SteamLaunchOptionsStandalone);
        var command = $"\"{executable}\"";
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            command += $" \"{typeof(App).Assembly.Location}\"";

        var gameDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return $"{command} {LaunchService.ShimFlag} {LaunchService.NoLauncher} "
            + $"{LaunchService.GameDirectoryOption} \"{gameDirectory}\" {LaunchService.SteamCommandOption} %command%";
    }

    internal static void LoadGlobalExtensionPath()
    {
        if (Environment.ProcessPath is not { } executable) return;
        if (Path.GetFileName(executable) is not (GameLocator.Executable or GameLocator.MaximumExecutable)) return;
        if (LaunchService.InstalledGameDirectory(executable) is not { } directory) return;

        try
        {
            var path = File.ReadAllText(GlobalPath(directory)).Trim();
            if (Path.IsPathFullyQualified(path))
                AppContext.SetData(LauncherSettings.GlobalExtensionDirectoryKey, path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Older installations can still use the launcher's default directory.
        }
    }

    internal static void StartGame(string steamClient, Guid monitorId)
    {
        using var request = StartSteam(steamClient, "-applaunch", GameLocator.SteamAppId,
            LaunchService.SteamMonitorPrefix + monitorId.ToString("N"));
    }

    private static Process StartSteam(string steamClient, params string[] arguments)
    {
        var start = new ProcessStartInfo(steamClient) { UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException(Strings.SteamStartFailed);
    }

    private static string GlobalPath(string directory) =>
        Path.Combine(directory, "data", GlobalPathFile);
}
