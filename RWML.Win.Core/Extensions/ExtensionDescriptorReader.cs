using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Rwml.Win.Core.Properties;
using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>Reads extension descriptors from UTF-8 property files without loading classes.</summary>
public static partial class ExtensionDescriptorReader
{
    public const string DescriptorEntry = "META-INF/extension.properties";

    /// <summary>
    /// Parsed descriptors keyed by full archive path. Every miss hashes the whole archive, and a
    /// single JVM package can be close to 100 MiB, so caching by the file's length and write stamp
    /// keeps refreshes and searches off the disk.
    /// </summary>
    private static readonly ConcurrentDictionary<string, CacheEntry> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly object CacheGate = new();

    private static long _parseCount;

    /// <summary>Number of descriptors actually parsed from disk (cache misses), for diagnostics.</summary>
    public static long ParseCount => Interlocked.Read(ref _parseCount);

    /// <summary>Number of archives currently cached.</summary>
    public static int CachedArchiveCount => Cache.Count;

    [GeneratedRegex("[vV]?[0-9]+(?:\\.[0-9]+){1,2}(?:-[0-9A-Za-z.-]+)?(?:\\+[0-9A-Za-z.-]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex MinVersionPattern();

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

        // Serialize misses so concurrent refreshes never hash the same large archive twice.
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

    /// <summary>Drops the cached descriptor after an archive was installed, replaced or removed.</summary>
    public static void Invalidate(string archive) =>
        Cache.TryRemove(Path.GetFullPath(archive), out _);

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

    private readonly record struct CacheEntry(long Length, DateTime LastWriteUtc,
        ExtensionDescriptor Descriptor);

    /// <summary>Built-in descriptors use the same format but have no source archive.</summary>
    public static ExtensionDescriptor ReadBuiltIn(Stream stream, string version)
    {
        var properties = JavaProperties.Load(stream, System.Text.Encoding.UTF8);
        properties.Set("version", properties.Get("version", version));
        return Descriptor(properties, null, 0, string.Empty);
    }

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
