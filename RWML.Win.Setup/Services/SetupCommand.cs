using System.IO;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Setup;

namespace Rwml.Win.Setup.Services;

public sealed record SetupProgress(string Stage, long Downloaded = 0, long Total = 0)
{
    public int? Percent => Total > 0
        ? (int)Math.Clamp(Downloaded * 100 / Total, 0, 100)
        : null;
}

/// <summary>Thrown when the game directory is missing or invalid for the requested operation.</summary>
public sealed class SetupLocationException : Exception
{
    public SetupLocationException(string message) : base(message)
    {
    }
}

/// <summary>Shared install/repair/restore pipeline used by the window and the CLI.</summary>
public static class SetupCommand
{
    public static string ResolveDirectory(string? directory)
    {
        if (!string.IsNullOrWhiteSpace(directory))
        {
            var full = Path.GetFullPath(directory.Trim('"'));
            if (!GameLocator.IsGameDirectory(full))
            {
                throw new SetupLocationException(
                    "所选目录中没有 game-lib.jar 和 Rusted Warfare.exe：\n\n" + full);
            }

            return full;
        }

        var detected = GameLocator.Detect();
        // Repair and restore only need the executable, but Install always needs the game jar.
        return detected ?? throw new SetupLocationException("未找到游戏目录，请使用 --dir 指定。");
    }

    public static async Task<GamePayload> AcquirePayloadAsync(SetupOptions options,
        IProgress<SetupProgress>? progress, Action<string> log,
        CancellationToken cancellationToken = default)
    {
        if (options.Payload == PayloadMode.Local)
        {
            if (string.IsNullOrWhiteSpace(options.Jar))
            {
                throw new InvalidOperationException("请选择本地的 game-lib.jar。");
            }

            log("正在校验本地 game-lib.jar...");
            var payload = GamePayloadSource.UseLocal(options.Jar);
            var payloadVersion = string.IsNullOrEmpty(payload.Version) ? "未知版本" : payload.Version;
            log("本地 game-lib.jar 已通过校验（RWML " + payloadVersion + "）。");
            progress?.Report(new SetupProgress("本地载荷已通过校验", 1, 1));
            return payload;
        }

        if (options.Payload == PayloadMode.Embedded)
        {
            var embedded = GamePayloadSource.FromEmbedded();
            if (embedded is not null)
            {
                log("使用安装包内置的 game-lib.jar（离线安装）。");
                progress?.Report(new SetupProgress("使用内置引擎", 1, 1));
                return embedded;
            }

            log("此安装包未内置 game-lib.jar，改为从 GitHub 下载最新发行版。");
        }

        log("正在联系 GitHub 获取 RWML 发行版...");
        var download = new Progress<PayloadProgress>(value =>
        {
            progress?.Report(new SetupProgress(value.Stage, value.Downloaded, value.Total));
            log(value.Stage);
        });
        return await GamePayloadSource.DownloadAsync(options.Tag, download, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<SetupOutcome> InstallAsync(SetupOptions options, string directory,
        IProgress<SetupProgress>? progress, Action<string> log,
        CancellationToken cancellationToken = default)
    {
        var payload = await AcquirePayloadAsync(options, progress, log, cancellationToken)
            .ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var outcome = SetupService.Install(directory, payload, null, log);
            if (options.InstallJava && JavaRuntime.BundledHome(directory) is null)
            {
                var systemHome = JavaRuntime.BestSystemHome();
                if (systemHome is not null)
                {
                    // A system-wide Java 25 already satisfies RWML; do not download a second copy.
                    log("已检测到系统 Java " + JavaRuntime.VersionOf(systemHome)
                        + "，直接使用：" + systemHome);
                }
                else
                {
                    log("正在安装 Java 25 到游戏目录...");
                    try
                    {
                        var javaProgress = new Progress<JavaProgress>(value =>
                        {
                            progress?.Report(new SetupProgress(value.Stage, value.Downloaded, value.Total));
                            log(value.Stage);
                        });
                        var home = JavaRuntime.ProvisionBundledAsync(directory, progress: javaProgress)
                            .GetAwaiter().GetResult();
                        log("Java 25 已安装：" + home);
                        var state = WrapperState.Read(directory)
                                    ?? WrapperState.Create(SetupService.Version, false);
                        state.WithJavaRuntime(true).Write(directory);
                    }
                    catch (Exception failure)
                    {
                        // The launcher and engine are already installed; Java can be added later from
                        // the WPF launcher or downloaded by the game on its first launch.
                        log("Java 25 安装失败：" + failure.Message);
                        log("可稍后在 WPF 启动器的设置页重试，或让游戏首次启动时自动下载。");
                    }
                }
            }

            return outcome;
        }, cancellationToken).ConfigureAwait(false);
    }

    public static SetupOutcome Repair(string directory, Action<string> log) =>
        SetupService.Repair(directory, null, log);

    public static bool Restore(string directory, Action<string> log) =>
        SetupService.Restore(directory, log);

    public static string Describe(SetupStatus status)
    {
        var parts = new List<string>();
        parts.Add(status.GameInstalled ? "游戏文件已就绪" : "游戏文件不完整");

        parts.Add(status.EntryInstalled ? "启动器已接管游戏入口" : "游戏入口仍是原版");
        parts.Add(status.JavaInstalled
            ? "Java 25 已预装"
            : status.SystemJavaHome is { } systemHome
                ? "使用系统 Java " + JavaRuntime.VersionOf(systemHome)
                : "未找到 Java 25");
        return string.Join(" · ", parts);
    }
}
