// ============================================================
// 文件：RWML.Win.Core/Extensions/ExtensionDescriptorReader.cs
// 职责：从扩展 JAR 的 META-INF/extension.properties 解析描述符（不加载类），并提供带缓存的读取与 SHA-256 计算。
// ============================================================
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Rwml.Win.Core.Properties;
using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>
/// 从扩展归档内的 UTF-8 属性文件读取描述符，全程不加载任何 Java 类。
/// 读取结果按文件长度与最后写入时间缓存，避免刷新与检索时反复解压大归档。
/// </summary>
public static partial class ExtensionDescriptorReader
{
    /// <summary>描述符在 JAR 中的固定位置。</summary>
    public const string DescriptorEntry = "META-INF/extension.properties";

    /// <summary>
    /// 已解析描述符的缓存，键为归档绝对路径。缓存未命中会完整哈希整个归档，
    /// 而单个 JVM 包可接近 100 MiB，因此用文件长度与写入时间做失效判断，避免反复读盘。
    /// </summary>
    private static readonly ConcurrentDictionary<string, CacheEntry> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>串行化缓存未命中的解析，防止并发刷新重复哈希同一大归档。</summary>
    private static readonly object CacheGate = new();

    /// <summary>实际从磁盘解析描述符的次数（缓存未命中计数）。</summary>
    private static long _parseCount;

    /// <summary>实际从磁盘解析描述符的次数（缓存未命中），用于诊断。</summary>
    public static long ParseCount => Interlocked.Read(ref _parseCount);

    /// <summary>当前缓存中的归档数量。</summary>
    public static int CachedArchiveCount => Cache.Count;

    /// <summary>校验 <c>minRwmlVersion</c> 是否形如 semver（可选 v 前缀及预发布/构建后缀）。</summary>
    [GeneratedRegex("[vV]?[0-9]+(?:\\.[0-9]+){1,2}(?:-[0-9A-Za-z.-]+)?(?:\\+[0-9A-Za-z.-]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex MinVersionPattern();

    /// <summary>
    /// 读取指定归档的描述符；命中缓存时直接返回，否则加锁解析并写入缓存。
    /// </summary>
    /// <param name="archive">归档路径。</param>
    /// <returns>解析得到的不可变描述符。</returns>
    /// <exception cref="ExtensionException">文件不存在、缺少描述符或格式非法时抛出。</exception>
    public static ExtensionDescriptor Read(string archive)
    {
        var full = Path.GetFullPath(archive);
        var info = new FileInfo(full);
        if (!info.Exists)
        {
            throw new ExtensionException("Extension archive not found: " + archive);
        }

        if (TryCached(full, info.Length, info.LastWriteTimeUtc, out var descriptor))
        {
            return descriptor;
        }

        // 串行化缓存未命中，确保并发刷新不会对同一大归档重复哈希。
        lock (CacheGate)
        {
            info.Refresh();
            if (!info.Exists)
            {
                throw new ExtensionException("Extension archive not found: " + archive);
            }

            if (TryCached(full, info.Length, info.LastWriteTimeUtc, out descriptor))
            {
                return descriptor;
            }

            descriptor = ReadUncached(full);
            Cache[full] = new CacheEntry(info.Length, info.LastWriteTimeUtc, descriptor);
            Interlocked.Increment(ref _parseCount);
            return descriptor;
        }
    }

    /// <summary>归档被安装、替换或删除后，丢弃其缓存描述符。</summary>
    public static void Invalidate(string archive) =>
        Cache.TryRemove(Path.GetFullPath(archive), out _);

    /// <summary>
    /// 尝试命中缓存：仅当文件长度与最后写入时间都一致时才视为有效。
    /// </summary>
    private static bool TryCached(string full, long length, DateTime lastWriteUtc,
        out ExtensionDescriptor descriptor)
    {
        if (Cache.TryGetValue(full, out var entry)
            && entry.Length == length
            && entry.LastWriteUtc == lastWriteUtc)
        {
            descriptor = entry.Descriptor;
            return true;
        }

        descriptor = null!;
        return false;
    }

    /// <summary>
    /// 打开归档读取描述符并计算 SHA-256；任何非扩展异常都会包装为 <see cref="ExtensionException"/>。
    /// </summary>
    private static ExtensionDescriptor ReadUncached(string full)
    {
        try
        {
            using var zip = ZipFile.OpenRead(full);
            var entry = zip.GetEntry(DescriptorEntry)
                ?? throw new ExtensionException("Missing " + DescriptorEntry + " in " + Path.GetFileName(full));
            using var stream = entry.Open();
            var properties = JavaProperties.Load(stream, System.Text.Encoding.UTF8);
            return Descriptor(properties, full, new FileInfo(full).Length, Sha256(full));
        }
        catch (ExtensionException)
        {
            throw;
        }
        catch (Exception failure)
        {
            throw new ExtensionException(
                "Unable to read descriptor from " + Path.GetFileName(full) + ": " + failure.Message, failure);
        }
    }

    /// <summary>缓存条目：记录文件长度、最后写入时间与解析结果，用于判断是否失效。</summary>
    private readonly record struct CacheEntry(long Length, DateTime LastWriteUtc,
        ExtensionDescriptor Descriptor);

    /// <summary>内置描述符格式相同，但没有源归档，因此尺寸为 0、摘要为空。</summary>
    public static ExtensionDescriptor ReadBuiltIn(Stream stream, string version)
    {
        var properties = JavaProperties.Load(stream, System.Text.Encoding.UTF8);
        properties.Set("version", properties.Get("version", version));
        return Descriptor(properties, null, 0, string.Empty);
    }

    /// <summary>
    /// 校验必填字段与版本格式，并把属性映射为不可变描述符。
    /// <paramref name="source"/> 为 null 表示内置扩展；否则同时记录归档路径、大小与摘要。
    /// </summary>
    private static ExtensionDescriptor Descriptor(JavaProperties properties, string? source, long size, string digest)
    {
        var id = Required(properties, "id");
        var resourcePack = Flag(properties, "resourcePack", "resource");
        var mainClass = Value(properties, "mainClass", string.Empty);
        if (mainClass.Length == 0 && !resourcePack)
        {
            throw new ExtensionException("Missing required 'mainClass' in " + DescriptorEntry);
        }

        var authors = SplitOnCommas(properties.Get("authors"));
        var author = Value(properties, "author", string.Empty);
        if (authors.Count == 0 && author.Length > 0)
        {
            authors.Add(author);
        }

        var minRwmlVersion = Value(properties, "minRwmlVersion", string.Empty);
        if (minRwmlVersion.Length > 0 && !MinVersionPattern().IsMatch(minRwmlVersion))
        {
            throw new ExtensionException("Invalid minRwmlVersion in " + DescriptorEntry + ": " + minRwmlVersion);
        }

        var dependsOn = Requirements(properties.Get("dependsOn"));
        return new ExtensionDescriptor
        {
            Id = id,
            Name = Value(properties, "name", id),
            Version = Value(properties, "version", "1.0.0"),
            Description = Value(properties, "description", string.Empty),
            Authors = authors,
            License = Value(properties, "license", string.Empty),
            LicenseUrl = Value(properties, "licenseUrl", string.Empty),
            Homepage = Value(properties, "homepage", string.Empty),
            Icon = Value(properties, "icon", string.Empty),
            Tags = Split(properties.Get("tags")),
            ApiVersion = Value(properties, "apiVersion", "1.0"),
            RequiredJavaVersion = ParseInt(Value(properties, "javaVersion", "8"), 8),
            MainClass = mainClass,
            UiFramework = Value(properties, "ui-framework", string.Empty),
            ResourcePack = resourcePack,
            DependsOn = dependsOn,
            LoadBefore = Split(properties.Get("loadBefore")),
            LoadAfter = Split(properties.Get("loadAfter")),
            Source = source,
            SourceSize = size,
            SourceSha256 = digest,
            MinRwmlVersion = minRwmlVersion,
        };
    }

    /// <summary>
    /// 解析布尔型属性，接受 <c>true</c>/<c>1</c>/<c>yes</c>/<c>on</c>，并支持多个别名键。
    /// </summary>
    private static bool Flag(JavaProperties properties, params string[] aliases)
    {
        foreach (var key in aliases)
        {
            var raw = Value(properties, key, string.Empty);
            if (raw.Length == 0)
            {
                continue;
            }

            var normalized = raw.ToLowerInvariant();
            return normalized is "true" or "1" or "yes" or "on";
        }

        return false;
    }

    private static List<string> Requirements(string? raw)
    {
        var tokens = ExtensionRequirement.Tokenize(raw);
        foreach (var token in tokens)
        {
            var requirement = ExtensionRequirement.Parse(token);
            if (requirement is not null && requirement.Constraint.Invalid)
            {
                throw new ExtensionException("Invalid version constraint in dependsOn: " + token);
            }
        }

        return tokens;
    }

    private static string Required(JavaProperties properties, string key)
    {
        var value = Value(properties, key, string.Empty);
        if (value.Length == 0)
        {
            throw new ExtensionException("Missing required '" + key + "' in " + DescriptorEntry);
        }

        return value;
    }

    private static string Value(JavaProperties properties, string key, string fallback)
    {
        var value = properties.Get(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static List<string> Split(string? raw)
    {
        var values = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return values;
        }

        foreach (var part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var piece in part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = piece.Trim();
                if (trimmed.Length > 0)
                {
                    values.Add(trimmed);
                }
            }
        }

        return values;
    }

    private static List<string> SplitOnCommas(string? raw)
    {
        var values = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return values;
        }

        foreach (var part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim();
            if (trimmed.Length > 0)
            {
                values.Add(trimmed);
            }
        }

        return values;
    }

    private static int ParseInt(string value, int fallback) =>
        int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;

    public static string Sha256(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string Sha256(Stream stream)
    {
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

/// <summary>Base failure for malformed or unusable extension archives.</summary>
public class ExtensionException : Exception
{
    public ExtensionException(string message) : base(message)
    {
    }

    public ExtensionException(string message, Exception? inner) : base(message, inner)
    {
    }
}
