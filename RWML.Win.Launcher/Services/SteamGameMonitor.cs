using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Launch;
using Rwml.Win.Launcher.Localization;

namespace Rwml.Win.Launcher.Services;

internal sealed class SteamGameMonitor(NamedPipeServerStream pipe) : ILaunchMonitor
{
    private sealed record Snapshot(bool Started = false, JavaProgress? Java = null, StagingProgress? Progress = null,
        StagingOutcome? Staging = null, string Log = "", string[]? LoadedIds = null, string[]? Problems = null,
        int? ExitCode = null, string? Error = null);

    private static string PipeName(Guid id) => $"RWML.Win.SteamLaunch.{id:N}";

    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<StagingOutcome> _staging = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile Snapshot _latest = new();
    public string RecentLog => _latest.Log;
    public IReadOnlyList<string> LoadedIds => _latest.LoadedIds ?? [];
    public IReadOnlyList<string> Problems => _latest.Problems ?? [];
    internal StagingProgress? CurrentProgress => _latest.Progress;
    public bool HasExited => _completion.Task.IsCompleted;
    public Task<int> Completion => _completion.Task;
    public event Action<StagingProgress>? ProgressChanged;

    internal static async Task<SteamGameMonitor> StartAsync(string steamClient, IProgress<JavaProgress> java,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var server = new NamedPipeServerStream(PipeName(id), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var monitor = new SteamGameMonitor(server);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            SteamEntry.StartGame(steamClient, id);
            try { await server.WaitForConnectionAsync(timeout.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException(Strings.SteamMonitorUnavailable);
            }

            _ = monitor.ReceiveAsync(java);
            await monitor._started.Task.WaitAsync(cancellationToken);
            return monitor;
        }
        catch
        {
            monitor.Dispose();
            throw;
        }
    }

    private async Task ReceiveAsync(IProgress<JavaProgress> java)
    {
        try
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            while (await reader.ReadLineAsync() is { } line)
            {
                var snapshot = JsonSerializer.Deserialize<Snapshot>(line)
                    ?? throw new InvalidDataException(Strings.SteamMonitorUnavailable);
                var previous = _latest;
                _latest = snapshot;
                if (snapshot.Java is { } preparation && preparation != previous.Java) java.Report(preparation);
                if (snapshot.Progress is { } progress && progress != previous.Progress) ProgressChanged?.Invoke(progress);
                if (snapshot.Started) _started.TrySetResult();
                if (snapshot.Staging is { TimedOut: false } staging) _staging.TrySetResult(staging);
                if (snapshot.Error is { } error) throw new IOException(error);
                if (snapshot.ExitCode is int exitCode)
                {
                    _started.TrySetException(new IOException(Strings.SteamMonitorUnavailable));
                    _completion.TrySetResult(exitCode);
                    return;
                }
            }
            throw new IOException(Strings.SteamMonitorUnavailable);
        }
        catch (Exception failure)
        {
            if (!_started.TrySetException(failure)) _completion.TrySetException(failure);
        }
    }

    public async Task<StagingOutcome> WaitForStagingAsync(CancellationToken cancellationToken = default)
    {
        // The pipe can fail before the worker has a chance to report staging.
        Task task;
        try
        {
            task = await Task.WhenAny(_staging.Task, Completion).WaitAsync(TimeSpan.FromSeconds(120), cancellationToken);
        }
        catch (TimeoutException)
        {
            return new StagingOutcome(false, false, true, Problems, _latest.Progress?.Percent ?? 0, null);
        }
        if (task == _staging.Task) return await _staging.Task;
        return new StagingOutcome(false, true, false, Problems, _latest.Progress?.Percent ?? 0, await Completion);
    }

    public void Stop()
    {
        if (!HasExited) pipe.WriteByte(1);
    }

    public void Dispose() => pipe.Dispose();

    internal static async Task<int> RunWorkerAsync(LauncherSession session, Guid id)
    {
        using var client = new NamedPipeClientStream(".", PipeName(id), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var stop = new CancellationTokenSource();
        try
        {
            await client.ConnectAsync(5000);
        }
        catch (Exception failure) when (failure is IOException or TimeoutException)
        {
            session.Log("Steam launch monitor unavailable: " + failure.Message);
            return 2;
        }

        var control = ReadStopAsync();
        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var job = GameProcessJob.Create(session.Log);
        var telemetry = new object();
        LaunchMonitor? game = null;
        JavaProgress? java = null;
        StagingProgress? progress = null;
        StagingOutcome? staging = null;
        var launch = LaunchAsync();
        try
        {
            Snapshot? lastSent = null;
            while (!launch.IsCompleted)
            {
                var snapshot = Capture();
                if (lastSent is null || snapshot.Started != lastSent.Started || snapshot.Java != lastSent.Java
                    || snapshot.Progress != lastSent.Progress || snapshot.Staging != lastSent.Staging || snapshot.Log != lastSent.Log)
                {
                    await SendAsync(snapshot);
                    lastSent = snapshot;
                }
                await Task.WhenAny(launch, Task.Delay(250));
            }

            var exitCode = await launch;
            await SendAsync(Capture() with { ExitCode = exitCode });
            return exitCode;
        }
        catch (Exception failure)
        {
            session.Log("Steam launch failed: " + failure);
            try { await SendAsync(Capture() with { Error = failure.Message }); }
            catch (IOException) { }
            return 2;
        }
        finally
        {
            stop.Cancel();
            try { await launch; }
            catch (Exception failure) { session.Log("Steam game cleanup: " + failure.Message); }
            await control;
            game?.Dispose();
        }

        async Task ReadStopAsync()
        {
            try { await client.ReadExactlyAsync(new byte[1], stop.Token); }
            catch (IOException) { }
            catch (OperationCanceledException) { return; }
            stop.Cancel();
        }

        Snapshot Capture()
        {
            lock (telemetry)
                return new Snapshot(game is not null, java, progress, staging, game?.RecentLog ?? "",
                    game?.LoadedIds.ToArray(), game?.Problems.ToArray());
        }

        Task SendAsync(Snapshot snapshot) => writer.WriteLineAsync(JsonSerializer.Serialize(snapshot));

        async Task<int> LaunchAsync()
        {
            var javaUpdates = new Progress<JavaProgress>(value => { lock (telemetry) java = value; });
            var monitor = await LaunchService.StartGameAsync(session.GameDirectory, session.ForwardedArguments,
                session.Log, javaUpdates, stop.Token);
            lock (telemetry) game = monitor;
            try
            {
                job?.Assign(monitor.Process, session.Log);
                monitor.ProgressChanged += value => { lock (telemetry) progress = value; };
                monitor.LineRead += line =>
                {
                    if (line.StartsWith("[rwml]", StringComparison.Ordinal)
                        || line.StartsWith("[rwml:1]", StringComparison.Ordinal)
                        || line.StartsWith("[builtin]", StringComparison.Ordinal))
                        session.Log(line);
                };
                StagingOutcome outcome;
                do
                {
                    outcome = await monitor.WaitForStagingAsync(stop.Token);
                    lock (telemetry) staging = outcome;
                }
                while (outcome.TimedOut);

                if (outcome.Problems.Count > 0 && !monitor.HasExited) monitor.Stop();
                return await monitor.Completion.WaitAsync(stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                if (!monitor.HasExited) monitor.Stop();
                return await monitor.Completion;
            }
            catch
            {
                if (!monitor.HasExited) monitor.Stop();
                throw;
            }
        }
    }
}
