using System.Diagnostics;
using Rwml.Win.Core.Game;

namespace Rwml.Win.Core.Launch;

/// <summary>
/// Starts the 64-bit game executable with the wrapper's arguments. The game's own native
/// bootstrap then takes over: it picks Java, relaunches with the saved JVM options and passes
/// <c>--rwml-no-launcher</c> through to RWML, so no Swing window is ever created.
/// </summary>
public static class LaunchService
{
    public const string NoLauncher = "--rwml-no-launcher";
    public const string ShimFlag = "--rwml-shim";
    public const string ManagerFlag = "--rwml-manager";
    public const string LaunchPlanOption = "--launch-plan";
    public const string GameDirectoryOption = "--game-dir";

    /// <summary>
    /// Removes wrapper-only switches and guarantees exactly one <c>--rwml-no-launcher</c> before
    /// the game sees its arguments.
    /// </summary>
    public static IReadOnlyList<string> GameArguments(IEnumerable<string>? arguments)
    {
        var result = new List<string>(ForwardedArguments(arguments));
        result.Add(NoLauncher);
        return result;
    }

    /// <summary>Removes wrapper switches and keeps the game's original arguments unchanged.</summary>
    public static IReadOnlyList<string> ForwardedArguments(IEnumerable<string>? arguments)
    {
        var result = new List<string>();
        var values = (arguments ?? Array.Empty<string>()).ToArray();
        for (var index = 0; index < values.Length; index++)
        {
            var argument = values[index];
            if (argument is NoLauncher or ShimFlag or ManagerFlag)
            {
                continue;
            }

            if (argument.Equals(LaunchPlanOption, StringComparison.OrdinalIgnoreCase)
                || argument.Equals(GameDirectoryOption, StringComparison.OrdinalIgnoreCase))
            {
                index++;
                continue;
            }

            if (argument.StartsWith(LaunchPlanOption + "=", StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith(GameDirectoryOption + "=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(argument);
        }

        return result;
    }

    /// <summary>Returns the 64-bit executable used to run the game.</summary>
    public static string GameExecutable(string gameDirectory) =>
        GameLocator.PreferredExecutable(gameDirectory)
        ?? throw new InvalidOperationException(
            GameLocator.MaximumExecutable + " was not found. Verify the game files in Steam.");

    public static LaunchPlan CreatePlan(string gameDirectory, IEnumerable<string>? forwarded)
    {
        var directory = Path.GetFullPath(gameDirectory);

        return new LaunchPlan
        {
            Executable = GameExecutable(directory),
            WorkingDirectory = directory,
            Arguments = GameArguments(forwarded).ToArray(),
        };
    }

    public static ProcessStartInfo BuildStartInfo(LaunchPlan plan)
    {
        if (!File.Exists(plan.Executable))
        {
            throw new InvalidOperationException("The game executable was not found: " + plan.Executable);
        }

        var info = new ProcessStartInfo(plan.Executable)
        {
            WorkingDirectory = plan.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = false,
        };
        foreach (var argument in plan.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return info;
    }

    /// <summary>
    /// Starts the game and returns immediately. Used by the launcher window when it was opened
    /// directly (not by Steam); the launcher closes itself while the game keeps running.
    /// </summary>
    public static LaunchMonitor StartGame(string gameDirectory, IEnumerable<string>? forwarded,
        Action<string>? log = null)
    {
        var plan = CreatePlan(gameDirectory, forwarded);
        var info = BuildStartInfo(plan);
        log?.Invoke("Launching: " + Describe(info));
        return LaunchMonitor.Start(info, log);
    }

    public static string Describe(ProcessStartInfo info)
    {
        var builder = new System.Text.StringBuilder();
        builder.Append('"').Append(info.FileName).Append('"');
        foreach (var argument in info.ArgumentList)
        {
            builder.Append(' ');
            if (argument.Contains(' ') || argument.Contains('\t'))
            {
                builder.Append('"').Append(argument.Replace("\"", "\\\"")).Append('"');
            }
            else
            {
                builder.Append(argument);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// The game directory derived from the launcher's own location. The wrapper either sits in
    /// <c>&lt;game&gt;\rwml-win\</c> (older layouts) or replaces the game executable directly in the
    /// game folder, so both placements are understood.
    /// </summary>
    public static string? InstalledGameDirectory(string launcherPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(launcherPath));
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        if (GameLocator.IsGameDirectory(directory))
        {
            return directory;
        }

        var parent = Path.GetDirectoryName(directory);
        return parent is not null && GameLocator.IsGameDirectory(parent) ? parent : null;
    }

    /// <summary>Resolves the game directory from CLI, environment, wrapper location, then detection.</summary>
    public static string? ResolveGameDirectory(string? explicitDirectory, string launcherPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory) && GameLocator.IsGameDirectory(explicitDirectory))
        {
            return Path.GetFullPath(explicitDirectory);
        }

        var environment = Environment.GetEnvironmentVariable("RWML_GAME_DIR");
        if (!string.IsNullOrWhiteSpace(environment) && GameLocator.IsGameDirectory(environment))
        {
            return Path.GetFullPath(environment);
        }

        var installed = InstalledGameDirectory(launcherPath);
        if (installed is not null)
        {
            return installed;
        }

        return GameLocator.Detect();
    }
}
