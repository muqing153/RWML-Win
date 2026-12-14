using Rwml.Win.Core.Game;
using Rwml.Win.Core.Launch;

namespace Rwml.Win.Launcher.Services;

/// <summary>
/// Starts the game without opening the WPF launcher window. Selected with
/// <c>--rwml-no-launcher</c> (for example from Steam's launch options), it reproduces the window's
/// start flow headlessly: it starts the game under a kill-on-close job, waits for extension
/// staging, then keeps this process alive until the game exits so the Steam session and overlay
/// continue to work.
/// </summary>
internal static class HeadlessLaunch
{
    public static async Task<int> RunAsync(LauncherSession session)
    {
        var log = session.Log;
        if (!session.HasGameExecutable)
        {
            log("Headless launch aborted: " + GameLocator.MaximumExecutable + " was not found.");
            return 2;
        }

        GameProcessJob? job = null;
        try
        {
            job = GameProcessJob.Create(log);
            var monitor = await LaunchService.StartGameAsync(session.GameDirectory, session.ForwardedArguments, log);
            job?.Assign(monitor.Process, log);

            monitor.LineRead += line =>
            {
                if (line.StartsWith("[rwml]", StringComparison.Ordinal)
                    || line.StartsWith("[rwml:1]", StringComparison.Ordinal)
                    || line.StartsWith("[builtin]", StringComparison.Ordinal))
                {
                    log(line);
                }
            };

            var staging = await monitor.WaitForStagingAsync();
            if (staging.Problems.Count > 0)
            {
                log("Startup failed: " + string.Join("; ", staging.Problems));
                monitor.Dispose();
                return 2;
            }

            if (staging.Exited && !staging.Completed)
            {
                var code = staging.ExitCode ?? 1;
                log("The game exited before extensions finished loading (" + code + ").");
                monitor.Dispose();
                return code == 0 ? 1 : code;
            }

            // Staging completed (or timed out and is still loading): keep the process alive until the
            // game exits so Steam keeps the session, overlay and playtime.
            var exitCode = await monitor.Completion;
            monitor.Dispose();
            return exitCode;
        }
        catch (Exception failure)
        {
            log("Headless launch failed: " + failure);
            return 2;
        }
        finally
        {
            job?.Dispose();
        }
    }
}