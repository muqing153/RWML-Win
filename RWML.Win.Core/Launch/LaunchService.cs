// ============================================================
// 文件：RWML.Win.Core/Launch/LaunchService.cs
// 职责：根据游戏目录构建启动计划（受管 JVM 或原生可执行文件），
//       生成进程启动信息并启动游戏；同时负责命令行参数清理与游戏目录解析。
// ============================================================
using System.Diagnostics;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;

namespace Rwml.Win.Core.Launch;

/// <summary>
/// 在兼容的 JVM 上启动 RWML，或对原版游戏直接使用原生可执行文件。
/// 本类只负责构建启动计划与创建进程，等待进程退出由 <see cref="LaunchMonitor"/> 负责。
/// </summary>
public static class LaunchService
{
    /// <summary>传给游戏、用于抑制 RWML 自带启动界面的开关。</summary>
    public const string NoLauncher = "--rwml-no-launcher";
    /// <summary>Steam shim 使用的内部开关。</summary>
    public const string ShimFlag = "--rwml-shim";
    /// <summary>管理器模式使用的内部开关。</summary>
    public const string ManagerFlag = "--rwml-manager";
    /// <summary>指定启动计划文件路径的选项。</summary>
    public const string LaunchPlanOption = "--launch-plan";
    /// <summary>指定游戏目录的选项。</summary>
    public const string GameDirectoryOption = "--game-dir";
    public const string SteamCommandOption = "--rwml-steam-command";
    public const string SteamMonitorPrefix = "--rwml-steam-monitor=";

    /// <summary>
    /// 去除仅属于包装器的开关，并保证在游戏收到参数前恰好附带一个 <c>--rwml-no-launcher</c>。
    /// </summary>
    /// <param name="arguments">包装器收到的原始参数。</param>
    /// <returns>应转发给游戏的参数列表。</returns>
    public static IReadOnlyList<string> GameArguments(IEnumerable<string>? arguments)
    {
        var result = new List<string>(ForwardedArguments(arguments));
        result.Add(NoLauncher);
        return result;
    }

    /// <summary>去除包装器专有开关，并保持游戏原有参数不变。</summary>
    /// <param name="arguments">包装器收到的原始参数。</param>
    /// <returns>过滤后的参数列表。</returns>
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

            if (argument.StartsWith(SteamMonitorPrefix, StringComparison.OrdinalIgnoreCase)) continue;

            if (argument == SteamCommandOption)
            {
                if (index + 1 < values.Length)
                {
                    var executable = Path.GetFileName(values[index + 1]);
                    if (executable.Equals(GameLocator.Executable, StringComparison.OrdinalIgnoreCase)
                        || executable.Equals(GameLocator.MaximumExecutable, StringComparison.OrdinalIgnoreCase))
                        index++;
                }
                continue;
            }

            // "--launch-plan <值>" / "--game-dir <值>"：跳过选项本身及其取值。
            if (argument.Equals(LaunchPlanOption, StringComparison.OrdinalIgnoreCase)
                || argument.Equals(GameDirectoryOption, StringComparison.OrdinalIgnoreCase))
            {
                index++;
                continue;
            }

            // "--launch-plan=<值>" / "--game-dir=<值>"：内部已含取值，直接丢弃整项。
            if (argument.StartsWith(LaunchPlanOption + "=", StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith(GameDirectoryOption + "=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(argument);
        }

        return result;
    }

    /// <summary>返回用于运行游戏的 64 位可执行文件路径。</summary>
    /// <param name="gameDirectory">游戏安装目录。</param>
    /// <returns>可执行文件的完整路径。</returns>
    public static string GameExecutable(string gameDirectory) =>
        RwxGame.IsDirectory(gameDirectory) ? Path.Combine(gameDirectory, RwxGame.Executable) : GameLocator.PreferredExecutable(gameDirectory)
        ?? throw new InvalidOperationException(
            GameLocator.MaximumExecutable + " was not found. Verify the game files in Steam.");

    /// <summary>
    /// 构建启动计划：若目标 JAR 是 RWML，则准备受管 JVM 并组装 Java 命令，否则使用原生可执行文件。
    /// </summary>
    /// <param name="gameDirectory">游戏安装目录。</param>
    /// <param name="forwarded">需要转发给游戏的参数。</param>
    /// <param name="progress">可选的 Java 运行时准备进度回调。</param>
    /// <param name="cancellationToken">用于中止运行时准备的取消令牌。</param>
    /// <returns>可直接交给 <see cref="BuildStartInfo"/> 的启动计划。</returns>
    public static async Task<LaunchPlan> CreatePlanAsync(string gameDirectory, IEnumerable<string>? forwarded,
        IProgress<JavaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetFullPath(gameDirectory);
        var jar = GameInstaller.EnginePath(directory);
        if (GameInstaller.IsRwmlJar(jar) && (!RwxGame.IsDirectory(directory) || RwxGame.HasEngineNatives(directory)))
        {
            // 原生可执行文件会先启动自带的 Java 13；较旧的 RWML 版本即使带有
            // --rwml-no-launcher 也会在查找更新 JVM 之前弹出 Swing 对话框，因此这里先
            // 直接准备受管的 JVM 运行时，绕开该对话框。
            var home = await Task.Run(() => JavaRuntime.ProvisionForLaunchAsync(directory,
                progress: progress, cancellationToken: cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var java = JavaRuntime.JavaExecutable(home)
                ?? throw new FileNotFoundException("Java executable not found in " + home);
            // libs 目录下的所有 JAR 连同 RWML 主 JAR 与游戏目录一起组成类路径。
            IEnumerable<string> libraries;
            var nativePath = ".";
            var needsBootstrap = false;
            if (RwxGame.IsDirectory(directory))
            {
                (libraries, needsBootstrap) = RwxGame.ReadLayout(directory);
                nativePath = Path.Combine(directory, "app", "natives");
            }
            else
            {
                libraries = Directory.EnumerateFiles(Path.Combine(directory, "libs"), "*.jar")
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
            }
            var classPath = string.Join(Path.PathSeparator, libraries.Prepend(jar).Append(directory));
            if (needsBootstrap)
                classPath = RwxGame.PrepareBootstrap(directory) + Path.PathSeparator + classPath;
            var args = GameArguments(forwarded);
            // 与原版启动器的默认参数保持一致；RWML 仍会应用已保存的 JVM 覆写设置。
            var command = new List<string>
            {
                // LaunchMonitor 按 UTF-8 解码两条管道；否则 Java 控制台流可能使用
                // Windows 代码页，与 file.encoding 无关。
                "-Dfile.encoding=UTF-8", "-Dstdout.encoding=UTF-8", "-Dstderr.encoding=UTF-8",
                "-Djava.library.path=" + nativePath, "-Xmx1000M", "-javaagent:" + jar,
                "-cp", classPath, needsBootstrap ? "RwxMain" : "com.corrodinggames.rts.java.Main",
            };
            if (!args.Contains("-log", StringComparer.OrdinalIgnoreCase))
            {
                command.Add("-log");
                command.Add("lastrun.log");
            }
            command.AddRange(args);
            return new LaunchPlan { Executable = java, WorkingDirectory = directory, Arguments = command.ToArray() };
        }

        return new LaunchPlan
        {
            Executable = GameExecutable(directory),
            WorkingDirectory = directory,
            Arguments = ForwardedArguments(forwarded).ToArray(),
            ExpectsRwmlStaging = false,
        };
    }

    /// <summary>把启动计划转换为不经过外壳执行的进程启动信息。</summary>
    /// <param name="plan">要执行的启动计划。</param>
    /// <returns>可交给 <see cref="LaunchMonitor.Start"/> 的启动信息。</returns>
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
            CreateNoWindow = true,
        };
        // 通过环境变量告知游戏它由外部启动器启动。
        info.Environment["RWML_EXTERNAL_LAUNCHER"] = "1";
        if (RwxGame.IsDirectory(plan.WorkingDirectory))
        {
            // JDK 加载 native 库时依赖库按 PATH 解析；RWX 的 libRocket 等 DLL 位于
            // app\natives，而 java.exe 的目录并不是这里，必须显式加入 PATH。
            var natives = Path.Combine(plan.WorkingDirectory, "app", "natives");
            var path = info.Environment.TryGetValue("PATH", out var current) ? current : null;
            info.Environment["PATH"] = string.IsNullOrEmpty(path)
                ? natives
                : natives + Path.PathSeparator + path;
        }
        foreach (var argument in plan.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return info;
    }

    /// <summary>
    /// 预留游戏实例、构建启动计划并启动游戏，返回已在读取输出的监视器。
    /// </summary>
    /// <param name="gameDirectory">游戏安装目录。</param>
    /// <param name="forwarded">需要转发给游戏的参数。</param>
    /// <param name="log">可选日志回调。</param>
    /// <param name="progress">可选的 Java 运行时准备进度回调。</param>
    /// <param name="cancellationToken">用于中止启动流程的取消令牌。</param>
    /// <returns>已启动游戏并开始读取输出的监视器。</returns>
    public static async Task<LaunchMonitor> StartGameAsync(string gameDirectory, IEnumerable<string>? forwarded,
        Action<string>? log = null, IProgress<JavaProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var reservation = GameInstance.Reserve(gameDirectory);
        ExtensionDirectoryOverride? extensions = null;
        try
        {
            var plan = await CreatePlanAsync(gameDirectory, forwarded, progress, cancellationToken);
            await Task.Run(() => GameInstance.CheckExisting(plan.WorkingDirectory, log), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(() => GameExtensionScope.Recover(plan.WorkingDirectory), cancellationToken);
            var info = BuildStartInfo(plan);
            var profile = LauncherSettings.Load().FindGame(plan.WorkingDirectory);
            if (plan.ExpectsRwmlStaging && profile?.ExtensionDirectoryOverride is { } directory)
            {
                var jar = GameInstaller.EnginePath(plan.WorkingDirectory);
                extensions = await Task.Run(() =>
                {
                    if (!string.IsNullOrWhiteSpace(profile.CustomExtensionDirectory))
                        VerifyExtensionDirectoryReadable(directory);
                    return ExtensionDirectoryOverride.Create(jar, directory);
                }, cancellationToken);
                extensions.PrependToClasspath(info.ArgumentList);
                log?.Invoke("RWML extensions directory: " + directory);
            }
            cancellationToken.ThrowIfCancellationRequested();
            log?.Invoke("Launching: " + Describe(info));
            // 互斥体的处置权移交给监视器，随游戏进程退出一起释放。
            return LaunchMonitor.Start(info, log, reservation, plan.ExpectsRwmlStaging, extensions);
        }
        catch
        {
            // 任一前置步骤失败都要立即释放预留，避免后续启动被误判为已有实例。
            try { extensions?.Dispose(); }
            finally { reservation.Dispose(); }
            throw;
        }
    }

    public static void VerifyExtensionDirectoryReadable(string directory)
    {
        if (!Path.IsPathFullyQualified(directory))
            throw new ArgumentException("An absolute extensions directory is required.", nameof(directory));

        // Enumeration surfaces missing directories and denied list access even when no archives exist.
        foreach (var archive in Directory.EnumerateFiles(directory, "*.jar"))
        {
            using var stream = File.Open(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
    }

    /// <summary>把进程启动信息格式化为可读的命令行文本，用于日志输出。</summary>
    /// <param name="info">进程启动信息。</param>
    /// <returns>带引号转义的命令行字符串。</returns>
    public static string Describe(ProcessStartInfo info)
    {
        var builder = new System.Text.StringBuilder();
        builder.Append('"').Append(info.FileName).Append('"');
        foreach (var argument in info.ArgumentList)
        {
            builder.Append(' ');
            // 含空白字符的参数需要加引号，并把内部引号转义为 \"。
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
    /// 从启动器自身位置推导游戏目录。包装器可能位于 <c>&lt;game&gt;\rwml-win\</c>
    /// （旧布局），也可能直接替换游戏目录中的可执行文件，因此两种放置方式都支持。
    /// </summary>
    /// <param name="launcherPath">启动器可执行文件的路径。</param>
    /// <returns>推导出的游戏目录；无法确定时返回 <c>null</c>。</returns>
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

    /// <summary>按命令行、环境变量、包装器位置、自动探测的先后顺序解析游戏目录。</summary>
    /// <param name="explicitDirectory">命令行显式指定的目录，可为 <c>null</c>。</param>
    /// <param name="launcherPath">启动器可执行文件的路径。</param>
    /// <returns>解析到的游戏目录；均失败时返回 <c>null</c>。</returns>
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
