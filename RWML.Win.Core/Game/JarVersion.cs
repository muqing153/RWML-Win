using System.IO.Compression;
using System.Text;
using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Game;

/// <summary>
/// Detects the RWML engine version from a <c>game-lib.jar</c> archive without executing Java code.
/// The canonical source is <c>META-INF/rwml/version.properties</c>, written by RWML's Gradle
/// packaging task; the jar manifest's <c>Implementation-Version</c> is used as a fallback so any
/// build that follows the standard manifest convention is still recognised.
/// </summary>
public static class JarVersion
{
    /// <summary>Value reported when no version can be identified.</summary>
    public const string Unknown = "unknown";

    private const string VersionPropertiesEntry = "META-INF/rwml/version.properties";
    private const string ManifestEntry = "META-INF/MANIFEST.MF";

    // Deliberately excludes the generic "Manifest-Version" (always "1.0", even on vanilla jars).
    private static readonly string[] ManifestKeys =
    {
        "Implementation-Version",
        "Specification-Version",
        "Bundle-Version",
        "RWML-Version",
    };

    /// <summary>
    /// Returns the detected engine version, or an empty string when the jar is missing, unreadable
    /// or carries no recognisable version.
    /// </summary>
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

    /// <summary>Like <see cref="Read"/> but yields <see cref="Unknown"/> when nothing is found.</summary>
    public static string ReadOrUnknown(string? jarPath)
    {
        var version = Read(jarPath);
        return version.Length == 0 ? Unknown : version;
    }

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
    /// Parses a jar manifest. Manifest values wrap at 72 bytes and continue on following lines that
    /// begin with a single space; those lines are unfolded so multi-line values survive intact.
    /// </summary>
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