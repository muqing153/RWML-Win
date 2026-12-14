// ============================================================
// 文件：RWML.Win.Core/Game/JarVersion.cs
// 职责：在不执行 Java 代码的前提下，从 game-lib.jar 归档中解析 RWML 引擎版本（优先 version.properties，其次 MANIFEST.MF）。
// ============================================================
using System.IO.Compression;
using System.Text;
using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Game;

/// <summary>
/// 在不执行 Java 代码的前提下，从 <c>game-lib.jar</c> 归档中识别 RWML 引擎版本。
/// 权威来源是 RWML 的 Gradle 打包任务写入的 <c>META-INF/rwml/version.properties</c>；
/// jar 清单的 <c>Implementation-Version</c> 作为回退，使任何遵循标准清单约定的构建仍能被识别。
/// </summary>
public static class JarVersion
{
    /// <summary>无法识别版本时返回的占位值。</summary>
    public const string Unknown = "unknown";

    /// <summary>权威版本信息所在的属性文件路径。</summary>
    private const string VersionPropertiesEntry = "META-INF/rwml/version.properties";

    /// <summary>回退使用的 jar 清单路径。</summary>
    private const string ManifestEntry = "META-INF/MANIFEST.MF";

    // 刻意排除通用的 "Manifest-Version"（原版 jar 上也恒为 "1.0"），只识别真正的版本字段。
    /// <summary>清单中可用于识别版本的标准/自定义键，按优先级排列。</summary>
    private static readonly string[] ManifestKeys =
    {
        "Implementation-Version",
        "Specification-Version",
        "Bundle-Version",
        "RWML-Version",
    };

    /// <summary>
    /// 返回检测到的引擎版本；当 jar 缺失、不可读或不含可识别版本时返回空字符串。
    /// </summary>
    /// <param name="jarPath">目标 jar 文件路径。</param>
    /// <returns>版本字符串，或空字符串。</returns>
    public static string Read(string? jarPath)
    {
        if (string.IsNullOrWhiteSpace(jarPath) || !File.Exists(jarPath))
        {
            return string.Empty;
        }

        try
        {
            using var archive = ZipFile.OpenRead(jarPath);
            var fromProperties = ReadVersionProperties(archive);
            return fromProperties.Length > 0 ? fromProperties : ReadManifest(archive);
        }
        catch (Exception)
        {
            // A locked, damaged or foreign archive simply has no detectable version.
            return string.Empty;
        }
    }

    /// <summary>与 <see cref="Read"/> 类似，但在未找到版本时返回 <see cref="Unknown"/>。</summary>
    /// <param name="jarPath">目标 jar 文件路径。</param>
    /// <returns>版本字符串，未识别时为 <see cref="Unknown"/>。</returns>
    public static string ReadOrUnknown(string? jarPath)
    {
        var version = Read(jarPath);
        return version.Length == 0 ? Unknown : version;
    }

    /// <summary>从归档内的 <c>version.properties</c> 读取版本，兼容多种键名。</summary>
    /// <param name="archive">已打开的 jar 归档。</param>
    /// <returns>版本字符串，未找到时为空字符串。</returns>
    private static string ReadVersionProperties(ZipArchive archive)
    {
        var entry = archive.GetEntry(VersionPropertiesEntry);
        if (entry is null)
        {
            return string.Empty;
        }

        using var stream = entry.Open();
        var properties = JavaProperties.Load(stream, Encoding.UTF8);
        foreach (var key in new[] { "version", "rwmlVersion", "rwml-version" })
        {
            var value = properties.Get(key);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return string.Empty;
    }

    /// <summary>从归档内清单解析版本，按 <see cref="ManifestKeys"/> 顺序匹配。</summary>
    /// <param name="archive">已打开的 jar 归档。</param>
    /// <returns>版本字符串，未找到时为空字符串。</returns>
    private static string ReadManifest(ZipArchive archive)
    {
        var entry = archive.GetEntry(ManifestEntry);
        if (entry is null)
        {
            return string.Empty;
        }

        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var fields = ParseManifest(reader.ReadToEnd());

        foreach (var key in ManifestKeys)
        {
            if (fields.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }


        return string.Empty;
    }

    /// <summary>
    /// 解析 jar 清单。清单值在 72 字节处会自动折行，并在下一行以单个空格开头继续；
    /// 此处会将这些续行展开，确保多行值完整保留。
    /// </summary>
    /// <param name="text">清单文本内容。</param>
    /// <returns>键到值的映射（键不区分大小写）。</returns>
    private static Dictionary<string, string> ParseManifest(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? currentKey = null;
        var currentValue = new StringBuilder();

        void Flush()
        {
            if (currentKey is not null)
            {
                fields[currentKey] = currentValue.ToString();
            }

            currentKey = null;
            currentValue.Clear();
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                Flush();
                continue;
            }

            if (line[0] == ' ' && currentKey is not null)
            {
                currentValue.Append(line[1..]);
                continue;
            }

            Flush();
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            currentKey = line[..colon].Trim();
            currentValue.Append(line[(colon + 1)..].TrimStart());
        }

        Flush();
        return fields;
    }
}