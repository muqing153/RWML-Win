// ============================================================
// 文件：RWML.Win.Core/Launch/LaunchMonitor.cs
// 职责：以重定向方式启动游戏，持续读取并解析其控制台输出，
//       向启动器转发扩展暂存进度、问题与最终退出码。
// ============================================================
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Rwml.Win.Core.Launch;

/// <summary>
/// 等待 RWML 完成扩展暂存的结果。
/// <c>Completed</c> 表示收到就绪信号；<c>Exited</c> 表示进程先于就绪退出；
/// <c>TimedOut</c> 表示等待超过时限；<c>Problems</c> 为去重后的问题描述；
/// <c>LastPercent</c> 为观察到的最高进度；<c>ExitCode</c> 仅在进程退出后非空。
/// </summary>
public readonly record struct StagingOutcome(
    bool Completed,
    bool Exited,
    bool TimedOut,
    IReadOnlyList<string> Problems,
    int LastPercent,
    int? ExitCode);

public interface ILaunchMonitor : IDisposable
{
    string RecentLog { get; }
    IReadOnlyList<string> LoadedIds { get; }
    IReadOnlyList<string> Problems { get; }
    bool HasExited { get; }
    Task<int> Completion { get; }
    event Action<StagingProgress>? ProgressChanged;
    Task<StagingOutcome> WaitForStagingAsync(CancellationToken cancellationToken = default);
    void Stop();
}

/// <summary>
/// 以重定向方式启动游戏，并把 RWML 的扩展暂存进度实时转给启动器。
/// 标准输出与标准错误两条管道必须持续读取，否则管道缓冲区写满后游戏进程会被阻塞。
/// 实例在存活期间持有被监视的进程，并通过 <c>Completion</c> 暴露等待退出的任务。
/// </summary>
public sealed class LaunchMonitor : ILaunchMonitor
{
    /// <summary>收到就绪或问题信号后额外等待的宽限时间，用于接收稍晚到达的 stderr 行。</summary>
    private static readonly TimeSpan StagingGrace = TimeSpan.FromMilliseconds(900);

    /// <summary>等待暂存完成的最长时间上限。</summary>
    private static readonly TimeSpan StagingTimeout = TimeSpan.FromSeconds(120);

    /// <summary>被监视的游戏进程。</summary>
    private readonly Process _process;
    private readonly bool _expectsRwmlStaging;
    /// <summary>持续读取标准输出的后台任务。</summary>
    private readonly Task _stdout;
    /// <summary>持续读取标准错误的后台任务。</summary>
    private readonly Task _stderr;
    /// <summary>等待进程退出并返回退出码的后台任务。</summary>
    private readonly Task<int> _completion;
    /// <summary>去重后的问题描述集合。</summary>
    private readonly HashSet<string> _problems = new(StringComparer.Ordinal);
    /// <summary>保护所有可变状态的同步锁。</summary>
    private readonly object _gate = new();

    // 立即开始缓存，覆盖 UI 事件处理器尚未挂接时输出的早期错误。
    private readonly Queue<string> _recentLines = new();
    private readonly HashSet<string> _loadedIds = new(StringComparer.Ordinal);
    private int _logLength;

    /// <summary>最近读取到的若干行控制台输出，用于失败诊断与界面展示。</summary>
    public string RecentLog
    {
        get { lock (_gate) return string.Join(Environment.NewLine, _recentLines); }
    }

    /// <summary>已成功加载的扩展 ID 列表，来源是 RWML 打印的加载完成标记。</summary>
    public IReadOnlyList<string> LoadedIds
    {
        get { lock (_gate) return _loadedIds.ToArray(); }
    }

    /// <summary>是否已切换到结构化 JSON 进度通道；切换后忽略旧式文本进度。</summary>
    private bool _external;
    /// <summary>是否已收到就绪信号。</summary>
    private bool _completed;
    /// <summary>收到就绪信号的 UTC 时间，用于计算宽限期。</summary>
    private DateTime _completedAt;
    /// <summary>首个问题出现的 UTC 时间，用于计算宽限期。</summary>
    private DateTime _firstProblemAt;
    /// <summary>观察到的最高进度百分比。</summary>
    private int _lastPercent;

    /// <summary>
    /// 接管已启动的进程：同时开始读取两条输出管道，并启动等待退出的任务。
    /// </summary>
    /// <param name="process">已启动且已完成输出重定向的游戏进程。</param>
    /// <param name="log">可选日志回调，用于输出诊断信息。</param>
    /// <param name="reservation">游戏实例互斥体，随进程退出一起释放。</param>
    /// <param name="expectsRwmlStaging">引擎是否会报告 RWML 扩展加载进度。</param>
    private LaunchMonitor(Process process, Action<string>? log, IDisposable? reservation, bool expectsRwmlStaging,
        IDisposable? extensions)
    {
        _process = process;
        _expectsRwmlStaging = expectsRwmlStaging;
        _stdout = Task.Run(() => Drain(process.StandardOutput, line => Handle(line)));
        _stderr = Task.Run(() => Drain(process.StandardError, line => Handle(line)));
        _completion = Task.Run(() =>
        {
            using (reservation)
            using (extensions)
            {
                process.WaitForExit();
                // 崩溃报告中也要包含最后的 stderr 行，即使暂存阶段已经结束。
                Task.WaitAll([_stdout, _stderr], 500);
                return process.ExitCode;
            }
        });
        log?.Invoke("Monitoring game output. PID " + process.Id);
    }

    /// <summary>暂存进度更新时触发，参数为合并后的整体进度。</summary>
    public event Action<StagingProgress>? ProgressChanged;

    /// <summary>解析到问题时触发，参数为问题描述。</summary>
    public event Action<string>? ProblemReported;

    /// <summary>每一行控制台输出都会触发，供日志记录与诊断使用。</summary>
    public event Action<string>? LineRead;

    /// <summary>被监视的游戏进程。</summary>
    public Process Process => _process;

    public bool HasExited => _process.HasExited;

    public void Stop() => _process.Kill(entireProcessTree: true);

    /// <summary>等待游戏进程退出的任务，结果为退出码。</summary>
    public Task<int> Completion => _completion;

    /// <summary>当前累计的去重问题列表。</summary>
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

    /// <summary>
    /// 开启输出重定向并启动游戏进程，返回用于接收进度的监视器。
    /// </summary>
    /// <param name="info">游戏进程的启动信息。</param>
    /// <param name="log">可选日志回调。</param>
    /// <param name="reservation">可选的游戏实例互斥体。</param>
    /// <param name="expectsRwmlStaging">引擎是否会报告 RWML 扩展加载进度。</param>
    /// <returns>已开始读取输出的监视器实例。</returns>
    public static LaunchMonitor Start(ProcessStartInfo info, Action<string>? log = null, IDisposable? reservation = null,
        bool expectsRwmlStaging = true, IDisposable? extensions = null)
    {
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.StandardOutputEncoding = Encoding.UTF8;
        info.StandardErrorEncoding = Encoding.UTF8;
        var process = Process.Start(info)
            ?? throw new InvalidOperationException("Windows did not start the game process.");
        return new LaunchMonitor(process, log, reservation, expectsRwmlStaging, extensions);
    }

    /// <summary>
    /// 等待以下任一情况先发生：引擎就绪（旧式加载器为 100%）、在宽限期后报告问题、
    /// 进程退出，或两分钟的保护性时限到期。
    /// </summary>
    /// <param name="cancellationToken">用于中止等待的取消令牌。</param>
    /// <returns>描述等待结束方式的结果。</returns>
    /// <remarks>问题与就绪都会先经过宽限期，以便收齐稍晚到达的 stderr 行。</remarks>
    public async Task<StagingOutcome> WaitForStagingAsync(CancellationToken cancellationToken = default)
    {
        var started = DateTime.UtcNow;
        var deadline = started + StagingTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 每轮在锁内取一次状态快照，避免持有锁去等待或阻塞。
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
                // 两条管道中可能还留有最终的报错或就绪事件，先给它们一点时间。
                await Task.WhenAny(Task.WhenAll(_stdout, _stderr), Task.Delay(500, cancellationToken));
                lock (_gate)
                {
                    problems = _problems.ToArray();
                    completed = _completed;
                    percent = _lastPercent;
                }
                return new StagingOutcome(completed, true, false, problems, percent, ExitCodeOrNull());
            }

            // 原版游戏不发送 RWML 就绪事件。保留短暂宽限期以捕获启动后立即退出的情况。
            if (!_expectsRwmlStaging && DateTime.UtcNow - started >= StagingGrace)
            {
                return new StagingOutcome(true, false, false, problems, percent, null);
            }

            if (DateTime.UtcNow >= deadline)
            {
                return new StagingOutcome(completed, false, true, problems, percent, ExitCodeOrNull());
            }

            // 低频轮询进程状态与进度，避免忙等。
            await Task.Delay(100, cancellationToken);
        }
    }

    /// <summary>RWML 输出的结构化进度帧（前缀 <c>[rwml:1]</c> 之后的 JSON 对象）。</summary>
    private sealed record LaunchEvent(string type, string stage, int percent, string message);

    /// <summary>
    /// 处理一行控制台输出：缓存日志、识别已加载扩展，并分别按结构化帧、
    /// 旧式进度行与失败行三种形式解析。
    /// </summary>
    /// <param name="line">从标准输出或标准错误读出的一行文本。</param>
    private void Handle(string line)
    {
        lock (_gate)
        {
            var display = line.Length > 16384 ? line[..16384] + "…" : line;
            _recentLines.Enqueue(display);
            _logLength += display.Length + 2;
            // 同时以字符总量和行数两个上限裁剪缓存，防止长时间运行导致内存膨胀。
            while (_logLength > 256 * 1024 || _recentLines.Count > 1500)
                _logLength -= _recentLines.Dequeue().Length + 2;

            // 形如 "[rwml] + ... [id]" 的行表示扩展加载完成，提取方括号中的 ID。
            if (line.StartsWith("[rwml]", StringComparison.Ordinal)
                && line.AsSpan(6).TrimStart().StartsWith("+ ") && line.EndsWith(']'))
            {
                var index = line.LastIndexOf('[');
                if (index > 6) _loadedIds.Add(line[(index + 1)..^1]);
            }
        }
        LineRead?.Invoke(line);

        const string prefix = "[rwml:1] ";
        if (line.StartsWith(prefix, StringComparison.Ordinal))
        {
            try
            {
                var frame = JsonSerializer.Deserialize<LaunchEvent>(line.AsSpan(prefix.Length));
                if (frame is null) return;
                switch (frame.type)
                {
                    case "progress" when frame.stage is "extensions" or "engine":
                        var value = Math.Clamp(frame.percent, 0, 100);
                        // 预留最后 1% 给显式的就绪信号：扩展阶段占 0-60%，引擎阶段占 60-99%。
                        var total = frame.stage == "extensions" ? value * 60 / 100 : 60 + value * 39 / 100;
                        lock (_gate)
                        {
                            if (!_external) _completed = false;
                            _external = true;
                            _lastPercent = Math.Max(_lastPercent, total);
                            total = _lastPercent;
                        }
                        ProgressChanged?.Invoke(new StagingProgress(total, frame.message ?? "", frame.stage));
                        break;
                    case "ready":
                        lock (_gate)
                        {
                            _external = true;
                            _completed = true;
                            _lastPercent = 100;
                            _completedAt = DateTime.UtcNow;
                        }
                        ProgressChanged?.Invoke(new StagingProgress(100, "", "ready"));
                        break;
                    case "error":
                        Record(frame.message ?? "RWML startup failed");
                        break;
                }
            }
            catch (JsonException)
            {
                // 忽略格式错误的帧，继续读取进程输出。
            }
            return;
        }

        if (StagingProgressParser.TryParse(line, out var progress))
        {
            lock (_gate)
            {
                if (_external) return;
                _lastPercent = Math.Max(_lastPercent, progress.Percent);
                if (progress.Percent >= 100)
                {
                    _completed = true;
                    _completedAt = DateTime.UtcNow;
                }
            }

            if (progress.Message.StartsWith("Skipped ", StringComparison.OrdinalIgnoreCase))
            {
                var skipped = progress.Message["Skipped ".Length..].Trim();
                // 资源包在与首选包竞争时被跳过属于正常情况，不应视为失败。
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

    /// <summary>判断一条“跳过”信息是否属于可忽略的资源包让位，而非真正的问题。</summary>
    /// <param name="detail">跳过信息的细节文本。</param>
    /// <returns>属于资源包让位时为 <c>true</c>。</returns>
    private static bool IsBenignSkip(string detail) =>
        detail.Contains("resource pack", StringComparison.OrdinalIgnoreCase)
        && detail.Contains("is active", StringComparison.OrdinalIgnoreCase);

    /// <summary>记录一个问题：去重后加入集合，并在首次出现时开始计算宽限时间。</summary>
    /// <param name="detail">问题描述文本。</param>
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

    /// <summary>在进程已退出时读取退出码，否则返回 <c>null</c>。</summary>
    /// <returns>退出码，或 <c>null</c>。</returns>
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

    /// <summary>逐行读取一条输出管道并把每行交给回调，直到管道关闭。</summary>
    /// <param name="reader">管道对应的流读取器。</param>
    /// <param name="onLine">每行文本的处理回调。</param>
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
            // 游戏退出导致管道关闭，没有内容可继续读取。
        }
    }

    /// <summary>释放被监视的进程句柄。</summary>
    public void Dispose()
    {
        if (_completion.IsCompleted)
        {
            _process.Dispose();
            return;
        }

        // The completion task still needs the process handle to wait for exit before
        // restoring the game's local extensions directory.
        _ = _completion.ContinueWith(_ => _process.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
