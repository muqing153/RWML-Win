using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Rwml.Win.Core.Repository;

/// <summary>Merges a main archive with platform-specific reusable fragments.</summary>
internal static partial class SplitExtensionArchive
{
    private const long MaxExpanded = 768L * 1024 * 1024;

    [GeneratedRegex("^classes(?:[2-9]|[1-9][0-9]+)?\\.dex$", RegexOptions.CultureInvariant)]
    private static partial Regex DexPattern();

    public static string System(string platform)
    {
        if (platform != "jvm")
        {
            return platform;
        }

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
                created.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var target = created.Open();
                using var source = entry.Open();
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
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
