namespace Rwml.Win.Core.Launch;

/// <summary>
/// Runs the game as a child process and keeps the wrapper process alive for the whole session.
/// Steam launches the wrapper (the game executable is the WPF launcher), so the wrapper owns the
/// Steam session, overlay and playtime. A kill-on-close job object makes Steam's Stop button
/// terminate the Java game process as well; the wrapper itself stays outside the job.
/// </summary>
public static class GameSession
{
    /// <summary>
    /// Starts the game and blocks until it exits. Returns the game's exit code.
    /// </summary>
    public static int Run(string gameDirectory, IEnumerable<string>? forwarded,
        Action<string>? log = null)
    {
        var plan = LaunchService.CreatePlan(gameDirectory, forwarded);
        var info = LaunchService.BuildStartInfo(plan);
        log?.Invoke("Launching: " + LaunchService.Describe(info));

        using var job = GameProcessJob.Create(log);
        using var monitor = LaunchMonitor.Start(info, log);
        job?.Assign(monitor.Process, log);
        log?.Invoke("Game process started. PID " + monitor.Process.Id);

        var exitCode = monitor.Completion.GetAwaiter().GetResult();
        log?.Invoke("Game process exited with code " + exitCode + ".");
        return exitCode;
    }
}