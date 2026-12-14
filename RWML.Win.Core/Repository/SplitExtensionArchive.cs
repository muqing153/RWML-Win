// ============================================================
// 文件：RWML.Win.Core/Repository/SplitExtensionArchive.cs
// 职责：把主归档与按平台挑选的可复用分片合并成可安装的单一归档，并对条目名与解压体积做安全校验。
// ============================================================

using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Rwml.Win.Core.Repository;

/// <summary>负责将主压缩包与平台相关的可复用分片合并为最终归档。</summary>
internal static partial class SplitExtensionArchive
{
    /// <summary>合并后允许的解压总字节上限（768 MiB），用于防御压缩炸弹。</summary>
    private const long MaxExpanded = 768L * 1024 * 1024;

    /// <summary>匹配 <c>classes.dex</c>、<c>classes2.dex</c> 等 Android 多 dex 文件名。</summary>
    [GeneratedRegex("^classes(?:[2-9]|[1-9][0-9]+)?\\.dex$", RegexOptions.CultureInvariant)]
    private static partial Regex DexPattern();

    /// <summary>把逻辑平台名展开为具体系统标识，例如 <c>jvm</c> 会展开成 <c>windows-x64</c>。</summary>
    /// <param name="platform">逻辑平台名；非 <c>jvm</c> 时原样返回。</param>
    /// <returns>用于匹配分片 <c>target</c> 的系统字符串，形如 <c>系统-架构</c>。</returns>
    public static string System(string platform)
    {
        if (platform != "jvm")
        {
            return platform;
        }

        // jvm 平台需结合当前运行时的操作系统与 CPU 架构，才能选中正确的原生分片。
        var os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macos"
            : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "linux"
            : RuntimeInformation.OSDescription.ToLowerInvariant();
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
        };
        return os + "-" + arch;
    }

    /// <summary>按分片名称分组，并为每个名称挑选唯一匹配目标系统的分片。</summary>
    /// <param name="parts">候选分片集合。</param>
    /// <param name="system">目标系统标识，用于与分片的 <c>Target</c> 匹配。</param>
    /// <returns>每个分片名称恰好对应一个被选中的分片。</returns>
    /// <exception cref="RepositoryException">存在不可用分片，或某名称在目标系统下没有唯一匹配时抛出。</exception>
    public static IReadOnlyList<ExtensionPart> Select(IEnumerable<ExtensionPart> parts, string system)
    {
        var groups = new Dictionary<string, List<ExtensionPart>>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            if (!part.Usable())
            {
                throw new RepositoryException("Invalid extension fragment");
            }

            if (!groups.TryGetValue(part.Name, out var group))
            {
                group = new List<ExtensionPart>();
                groups[part.Name] = group;
            }

            group.Add(part);
        }

        var selected = new List<ExtensionPart>();
        foreach (var group in groups)
        {
            var matches = group.Value.Where(part => part.AppliesTo(system)).ToList();
            if (matches.Count != 1)
            {
                throw new RepositoryException("No unique " + group.Key + " fragment for " + system);
            }

            selected.Add(matches[0]);
        }

        return selected;
    }

    /// <summary>按输入顺序把多个 ZIP 的条目合并写入结果归档，并校验条目名、去重与解压体积。</summary>
    /// <param name="inputs">待合并的 ZIP 文件路径列表，顺序即合并顺序。</param>
    /// <param name="result">输出归档路径，已存在时覆盖。</param>
    /// <param name="android">为 true 时把重复的多 dex 文件重新编号为 <c>classes.dex</c>、<c>classes2.dex</c> 等。</param>
    /// <exception cref="RepositoryException">条目名非法、条目重复或解压后体积超限时抛出。</exception>
    public static void Join(IReadOnlyList<string> inputs, string result, bool android)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var dexNumber = 0;
        long remaining = MaxExpanded;
        var buffer = new byte[32 * 1024];
        using var output = new FileStream(result, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zipOutput = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var input in inputs)
        {
            using var zip = ZipFile.OpenRead(input);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                if (name.EndsWith('/') || name.EndsWith('\\'))
                {
                    continue;
                }

                if (name.StartsWith('/') || name.Contains('\\', StringComparison.Ordinal)
                    || name.Split('/').Contains("..", StringComparer.Ordinal) || seen.Count >= 100_000)
                {
                    // 拒绝绝对路径、反斜杠与 “..” 目录穿越，并限制条目总数防止异常膨胀。
                    throw new RepositoryException("Invalid fragment archive entry");
                }

                if (android && DexPattern().IsMatch(name))
                {
                    dexNumber++;
                    name = dexNumber == 1 ? "classes.dex" : "classes" + dexNumber + ".dex";
                }

                if (!seen.Add(name))
                {
                    throw new RepositoryException("Duplicate fragment entry " + name);
                }

                var created = zipOutput.CreateEntry(name, CompressionLevel.Optimal);
                // 固定时间戳为 1980-01-01，让合并结果可复现，避免因时间差异导致哈希变化。
                created.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var target = created.Open();
                using var source = entry.Open();
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    // 逐块累计解压字节数，超出上限立即中止，防止压缩炸弹耗尽磁盘。
                    remaining -= read;
                    if (remaining < 0)
                    {
                        throw new RepositoryException("Expanded archive exceeds size limit");
                    }

                    target.Write(buffer, 0, read);
                }
            }
        }
    }
}
