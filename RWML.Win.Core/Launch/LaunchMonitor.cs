using System.Diagnostics;
using System.Text;

namespace Rwml.Win.Core.Launch;

/// <summary>Result of waiting for RWML to finish staging extensions.</summary>
public readonly record struct StagingOutcome(
    bool Completed,
    bool Exited,
    bool TimedOut,
    IReadOnlyList<string> Problems,
    int LastPercent,
    int? ExitCode);

/// <summary>
/// Starts the game with redirected output and streams RWML's staging progress to the launcher.
/// The redirect must be drained continuously; an unread pipe would eventually block the game.
/// </summary>
public sealed class LaunchMonitor : IDisposable
{
    private static readonly TimeSpan StagingGrace = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan StagingTimeout = TimeSpan.FromSeconds(120);

    private readonly Process _process;
    private readonly Task _stdout;
    private readonly Task _stderr;
    private readonly Task<int> _completion;
    private readonly HashSet<string> _problems = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    private bool _completed;
    private DateTime _completedAt;
    private DateTime _firstProblemAt;
    private int _lastPercent;

    private LaunchMonitor(Process process, Action<string>? log)
    {
        _process = process;
        _stdout = Task.Run(() => Drain(process.StandardOutput, line => Handle(line)));
        _stderr = Task.Run(() => Drain(process.StandardError, line => Handle(line)));
        _completion = Task.Run(() =>
        {
            process.WaitForExit();
            return process.ExitCode;
        });
        log?.Invoke("Monitoring game output. PID " + process.Id);
    }

    public event Action<StagingProgress>? ProgressChanged;

    public event Action<string>? ProblemReported;

    /// <summary>Every console line, for logging and diagnostics.</summary>
    public event Action<string>? LineRead;

    public Process Process => _process;

    public Task<int> Completion => _completion;

    public IReadOnlyList<string> Problems
    {
        get
        {
            lock (_gate)
            {
                return _problems.ToArray();
            }
        }
    }

    public static LaunchMonitor Start(ProcessStartInfo info, Action<string>? log = null)
    {
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.StandardOutputEncoding = Encoding.UTF8;
        info.StandardErrorEncoding = Encoding.UTF8;
        var process = Process.Start(info)
            ?? throw new InvalidOperationException("Windows did not start the game process.");
        return new LaunchMonitor(process, log);
    }

    /// <summary>
    /// Waits until staging reaches 100%, reports a problem (after a short grace period so late
    /// stderr lines arrive), the process exits, or the two-minute guard expires.
    /// </summary>
    public async Task<StagingOutcome> WaitForStagingAsync(CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + StagingTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<string> problems;
            bool completed;
            DateTime completedAt;
            DateTime firstProblemAt;
            int percent;
            lock (_gate)
            {
                problems = _problems.ToArray();
                completed = _completed;
                completedAt = _completedAt;
                firstProblemAt = _firstProblemAt;
                percent = _lastPercent;
            }

            if (completed && DateTime.UtcNow - completedAt >= StagingGrace)
            {
                return new StagingOutcome(completed, false, false, problems, percent, ExitCodeOrNull());
            }

            if (problems.Count > 0 && firstProblemAt != default
                && DateTime.UtcNow - firstProblemAt >= StagingGrace)
            {
                return new StagingOutcome(completed, false, false, problems, percent, ExitCodeOrNull());
            }

            if (_process.HasExited)
            {
                return new StagingOutcome(completed, true, false, problems, percent, ExitCodeOrNull());
            }

            if (DateTime.UtcNow >= deadline)
            {
                return new StagingOutcome(completed, false, true, problems, percent, ExitCodeOrNull());
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    private void Handle(string line)
    {
        LineRead?.Invoke(line);

        if (StagingProgressParser.TryParse(line, out var progress))
        {
            lock (_gate)
            {
                if (progress.Percent > _lastPercent)
                {
                    _lastPercent = progress.Percent;
                }

                if (progress.Percent >= 100)
                {
                    _completed = true;
                    _completedAt = DateTime.UtcNow;
                }
            }

            if (progress.Message.StartsWith("Skipped ", StringComparison.OrdinalIgnoreCase))
            {
                var skipped = progress.Message["Skipped ".Length..].Trim();
                // A resource pack that loses to the preferred pack is expected, not a failure.
                if (!IsBenignSkip(skipped))
                {
                    Record(skipped);
                }
            }

            ProgressChanged?.Invoke(progress);
        }

        if (StagingProgressParser.TryFailure(line, out var detail))
        {
            Record(detail);
        }
    }

    private static bool IsBenignSkip(string detail) =>
        detail.Contains("resource pack", StringComparison.OrdinalIgnoreCase)
        && detail.Contains("is active", StringComparison.OrdinalIgnoreCase);

    private void Record(string detail)
    {
        bool added;
        lock (_gate)
        {
            added = _problems.Add(detail);
            if (added && _firstProblemAt == default)
            {
                _firstProblemAt = DateTime.UtcNow;
            }
        }

        if (added)
        {
            ProblemReported?.Invoke(detail);
        }
    }

    private int? ExitCodeOrNull()
    {
        try
        {
            return _process.HasExited ? _process.ExitCode : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Drain(StreamReader reader, Action<string> onLine)
    {
        try
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                onLine(line);
            }
        }
        catch (Exception)
        {
            // The pipe closed because the game exited; nothing left to read.
        }
    }

    public void Dispose()
    {
        try
        {
            _process.Dispose();
        }
        catch (Exception)
        {
        }
    }
}