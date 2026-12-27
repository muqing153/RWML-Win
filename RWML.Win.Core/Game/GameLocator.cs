// ============================================================
// 文件：RWML.Win.Core/Game/GameLocator.cs
// 职责：在无需用户先指定路径的情况下自动查找并校验 Rusted Warfare 安装目录（Steam 库、卸载注册表、常见路径），并给出应运行的可执行文件。
// ============================================================
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Rwml.Win.Core.Game;

/// <summary>
/// 在无需用户先指定路径的情况下查找 Rusted Warfare 安装目录。做法与随 RWML 分发的安装器一致：
/// 遍历 Steam 库、卸载注册表项以及常见目录。
/// </summary>
public static partial class GameLocator
{
    /// <summary>游戏安装目录的固定文件夹名。</summary>
    public const string FolderName = "Rusted Warfare";
    public const string SteamAppId = "647960";

    public static string? SteamClientForGame(string gameDirectory)
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        foreach (var root in SteamRoots())
        {
            var client = Path.Combine(root, "steam.exe");
            if (!File.Exists(client)) continue;

            try
            {
                foreach (var library in Libraries(root))
                {
                    var steamApps = Path.Combine(library, "steamapps");
                    var common = Path.GetFullPath(Path.Combine(steamApps, "common"));
                    if (!string.Equals(Path.GetDirectoryName(directory), common, IgnoreCase)) continue;

                    var manifest = Path.Combine(steamApps, $"appmanifest_{SteamAppId}.acf");
                    if (!File.Exists(manifest)) continue;

                    var text = File.ReadAllText(manifest);
                    var installName = SteamInstallDirectory().Match(text).Groups["directory"].Value;
                    if (string.Equals(Path.GetFileName(directory), installName, IgnoreCase)) return client;
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // An unreadable library cannot confirm that Steam installed this copy.
            }
        }

        return null;
    }

    /// <summary>64 位原生启动器的可执行文件名。</summary>
    public const string MaximumExecutable = "Rusted Warfare - 64.exe";

    /// <summary>32 位原生启动器的可执行文件名。</summary>
    public const string Executable = "Rusted Warfare.exe";

    /// <summary>游戏引擎 jar 的固定文件名。</summary>
    public const string JarName = "game-lib.jar";

    /// <summary>包装器替换 32 位原生启动器时创建的备份文件名。</summary>
    public const string ExecutableBackup = Executable + ".rwml-original";

    /// <summary>包装器替换 64 位原生启动器时创建的备份文件名。</summary>
    public const string MaximumExecutableBackup = MaximumExecutable + ".rwml-original";

    /// <summary>路径比较统一采用的不区分大小写比较方式。</summary>
    private static readonly StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// 汇总所有可能的游戏目录候选（Steam 各库、卸载注册表项、常见路径），
    /// 结果已去重但尚未验证是否为完整安装。
    /// </summary>
    /// <returns>候选游戏目录列表。</returns>
    public static IReadOnlyList<string> SteamCandidates()
    {
        var found = new List<string>();
        foreach (var steam in SteamRoots())
        {
            Add(found, Path.Combine(steam, "steamapps", "common", FolderName));
            foreach (var library in Libraries(steam))
            {
                Add(found, Path.Combine(library, "steamapps", "common", FolderName));
            }
        }

        return found;
    }

    public static IReadOnlyList<string> OtherCandidates()
    {
        var found = new List<string>();
        foreach (var location in UninstallLocations())
        {
            Add(found, location);
        }

        foreach (var guess in CommonPaths())
        {
            Add(found, guess);
        }

        return found;
    }

    public static IReadOnlyList<string> Candidates() =>
        SteamCandidates().Concat(OtherCandidates()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();


    /// <summary>返回第一个看起来是完整安装的目录。</summary>
    /// <returns>检测到的游戏目录，未找到则为 <c>null</c>。</returns>
    public static string? Detect()
    {
        foreach (var candidate in Candidates())
        {
            if (IsGameDirectory(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static bool IsSupportedDirectory(string? path) =>
        !string.IsNullOrWhiteSpace(path) && (IsGameDirectory(path) || RwxGame.IsDirectory(path));

    /// <summary>当目录同时包含引擎 jar 与任一游戏可执行文件时，即视为合格目录。</summary>
    /// <param name="path">待检查的目录路径。</param>
    /// <returns>是否为游戏目录。</returns>
    public static bool IsGameDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        var hasJar = File.Exists(Path.Combine(path, JarName));
        var hasExecutable = File.Exists(Path.Combine(path, Executable))
            || File.Exists(Path.Combine(path, MaximumExecutable));
        return hasJar && hasExecutable;
    }

    /// <summary>
    /// 校验目录是否为完整可用的安装：要求 jar、可执行文件以及 <c>libs/</c> 下的关键库均非空存在，
    /// 缺失时抛 <see cref="InvalidOperationException"/> 并列出问题项。
    /// </summary>
    /// <param name="path">游戏目录路径。</param>
    public static void VerifyInstallation(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            throw new InvalidOperationException("The selected game directory does not exist.");
        }

        var missing = new List<string>();
        if (!NonEmptyFile(Path.Combine(path, JarName)))
        {
            missing.Add(JarName);
        }

        if (!NonEmptyFile(Path.Combine(path, Executable))
            && !NonEmptyFile(Path.Combine(path, MaximumExecutable)))
        {
            missing.Add(Executable + " / " + MaximumExecutable);
        }

        var libraries = Path.Combine(path, "libs");
        if (!Directory.Exists(libraries))
        {
            missing.Add("libs/");
        }
        else
        {
            foreach (var library in new[] { "lwjgl.jar", "slick.jar" })
            {
                if (!NonEmptyFile(Path.Combine(libraries, library)))
                {
                    missing.Add("libs/" + library);
                }
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException("The game installation is incomplete. Missing or empty: "
                + string.Join(", ", missing) + ". Verify the game files in Steam and try again.");
        }
    }

    /// <summary>
    /// 优先使用当前的原版 64 位入口。接管后使用 <c>.rwml-original</c> 备份，
    /// 先检查 64 位备份，再检查 32 位备份。
    /// 备份缺失时返回 <c>null</c> 而非造成递归启动。
    /// </summary>
    /// <param name="directory">游戏目录。</param>
    /// <returns>应运行的可执行文件路径，无法确定时为 <c>null</c>。</returns>
    public static string? PreferredExecutable(string directory)
    {
        var maximum = Path.Combine(directory, MaximumExecutable);
        if (File.Exists(maximum) && !SetupService.IsWrapper(maximum))
        {
            return maximum;
        }

        var original = Path.Combine(directory, MaximumExecutableBackup);
        if (File.Exists(original) && !SetupService.IsWrapper(original))
        {
            return original;
        }

        var backup32 = Path.Combine(directory, ExecutableBackup);
        return File.Exists(backup32) && !SetupService.IsWrapper(backup32) ? backup32 : null;
    }

    /// <summary>判断路径是否为存在且长度大于 0 的文件。</summary>
    private static bool NonEmptyFile(string path) =>
        File.Exists(path) && new FileInfo(path).Length > 0;

    /// <summary>从注册表与常见安装位置收集所有 Steam 根目录。</summary>
    private static IEnumerable<string> SteamRoots()
    {
        var roots = new List<string>();
        AddRoot(roots, ReadValue(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"));
        AddRoot(roots, ReadValue(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"));
        AddRoot(roots, ReadValue(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"));

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFilesX86))
        {
            AddRoot(roots, Path.Combine(programFilesX86, "Steam"));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles))
        {
            AddRoot(roots, Path.Combine(programFiles, "Steam"));
        }

        return roots;
    }

    /// <summary>规范化并去重地添加一个根目录（不区分大小写）。</summary>
    private static void AddRoot(List<string> roots, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        var normalized = path.TrimEnd('\\', '/');
        if (!roots.Exists(existing => string.Equals(existing, normalized, IgnoreCase)))
        {
            roots.Add(normalized);
        }
    }

    /// <summary>解析 <c>libraryfolders.vdf</c>，列出该 Steam 根下的所有游戏库目录。</summary>
    private static IEnumerable<string> Libraries(string steamRoot)
    {
        var libraries = new List<string> { steamRoot };
        var manifest = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(manifest))
        {
            // VDF 中路径以双反斜杠转义，读取后需还原为单反斜杠。
            var text = File.ReadAllText(manifest);
            foreach (Match match in LibraryPath().Matches(text))
            {
                var library = match.Groups["path"].Value.Replace("\\\\", "\\");
                if (Directory.Exists(library)
                    && !libraries.Exists(existing => string.Equals(existing, library, IgnoreCase)))
                {
                    libraries.Add(library);
                }
            }
        }

        return libraries;
    }

    /// <summary>扫描卸载注册表项，找出卸载信息中显示名匹配游戏的安装目录。</summary>
    private static IEnumerable<string> UninstallLocations()
    {
        var locations = new List<string>();
        var keys = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        };

        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var keyPath in keys)
            {
                try
                {
                    using var root = hive.OpenSubKey(keyPath);
                    if (root is null)
                    {
                        continue;
                    }

                    foreach (var name in root.GetSubKeyNames())
                    {
                        using var entry = root.OpenSubKey(name);
                        var display = entry?.GetValue("DisplayName") as string;
                        var location = entry?.GetValue("InstallLocation") as string;
                        if (display is not null
                            && display.Contains(FolderName, StringComparison.OrdinalIgnoreCase)
                            && !string.IsNullOrWhiteSpace(location))
                        {
                            locations.Add(location!.TrimEnd('\\', '/'));
                        }
                    }
                }
                catch (Exception)
                {
                    // A locked or malformed registry key must not hide the other locations.
                }
            }
        }

        return locations;
    }

    /// <summary>生成 Program Files 下的常见 Steam 默认安装路径。</summary>
    private static IEnumerable<string> CommonPaths()
    {
        var bases = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        foreach (var root in bases)
        {
            if (!string.IsNullOrEmpty(root))
            {
                yield return Path.Combine(root, "Steam", "steamapps", "common", FolderName);
            }
        }
    }

    /// <summary>安全读取注册表字符串值，键不存在或不可访问时返回 <c>null</c>。</summary>
    private static string? ReadValue(RegistryKey hive, string keyPath, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(keyPath);
            return key?.GetValue(name) as string;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>规范化斜杠并去重地添加候选路径（不区分大小写）。</summary>
    private static void Add(List<string> target, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var normalized = path.Replace('/', '\\').TrimEnd('\\');
        if (!target.Exists(existing => string.Equals(existing, normalized, IgnoreCase)))
        {
            target.Add(normalized);
        }
    }

    /// <summary>用于从 <c>libraryfolders.vdf</c> 中提取 <c>"path"</c> 字段的正则。</summary>
    [GeneratedRegex("\"installdir\"\\s+\"(?<directory>[^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SteamInstallDirectory();

    [GeneratedRegex("\"path\"\\s+\"(?<path>[^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex LibraryPath();
}
