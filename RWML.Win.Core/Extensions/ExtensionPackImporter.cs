using System.IO.Compression;

namespace Rwml.Win.Core.Extensions;

/// <summary>
/// Extracts extension jars from a zip pack and hands each one to the library.
/// Member paths are never reused on disk, so a malicious archive cannot escape the staging directory.
/// </summary>
public static class ExtensionPackImporter
{
    private const long MaxMemberBytes = 128L * 1024 * 1024;
    private const int MaxMembers = 256;

    public delegate ExtensionEntry? Installer(string jar, string member);

    public sealed class Result
    {
        public Result(ExtensionPackManifest manifest, ExtensionPackReport report)
        {
            Manifest = manifest;
            Report = report;
        }

        public ExtensionPackManifest Manifest { get; }

        public ExtensionPackReport Report { get; }
    }

    public static Result ImportPack(string pack, string staging, Installer installer) =>
        ImportMembers(pack, staging, (jar, member) => (installer(jar, member), null));

    internal static Result ImportMembers(string pack, string staging,
        Func<string, string, (ExtensionEntry? Entry, string? Conflict)> install)
    {
        var skipped = new List<string>();
        var failed = new Dictionary<string, string>(StringComparer.Ordinal);
        var imported = new List<ExtensionEntry>();
        using var zip = ZipFile.OpenRead(pack);
        var manifest = ExtensionPackManifest.Read(zip);
        var members = Members(zip);
        if (members.Count == 0)
        {
            throw new IOException("The pack contains no extension jars");
        }

        foreach (var member in members)
        {
            var extracted = Path.Combine(staging, "member-" + Guid.NewGuid().ToString("N") + ".jar");
            try
            {
                Extract(zip, member, extracted);
                var (entry, conflict) = install(extracted, member.FullName);
                if (conflict is not null)
                {
                    failed[member.FullName] = conflict;
                }
                else if (entry is null)
                {
                    skipped.Add(member.FullName + ": the same version is already installed");
                }
                else
                {
                    imported.Add(entry);
                }
            }
            catch (IOException failure)
            {
                failed[member.FullName] = failure.Message;
            }
            catch (Exception failure)
            {
                failed[member.FullName] = failure.Message;
            }
            finally
            {
                try
                {
                    File.Delete(extracted);
                }
                catch (IOException)
                {
                    // The importer never reuses the staging path, so a locked temporary file
                    // only delays cleanup and cannot corrupt the install.
                }
            }
        }

        return new Result(manifest,
            new ExtensionPackReport(manifest.Name, manifest.Version, imported, skipped, failed));
    }

    private static List<ZipArchiveEntry> Members(ZipArchive zip)
    {
        var members = new List<ZipArchiveEntry>();
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                continue;
            }

            var name = entry.FullName;
            if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Archive tools add resource forks and metadata that are not extensions.
            if (name.StartsWith("__MACOSX/", StringComparison.Ordinal) || name.Contains("/._", StringComparison.Ordinal))
            {
                continue;
            }

            members.Add(entry);
            if (members.Count > MaxMembers)
            {
                throw new IOException("The pack contains more than " + MaxMembers + " jars");
            }
        }

        members.Sort((left, right) => string.CompareOrdinal(left.FullName, right.FullName));
        return members;
    }

    private static void Extract(ZipArchive zip, ZipArchiveEntry entry, string target)
    {
        using var input = entry.Open();
        using var output = File.Create(target);
        var buffer = new byte[16384];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > MaxMemberBytes)
            {
                throw new IOException(entry.FullName + " exceeds 128 MiB");
            }

            output.Write(buffer, 0, read);
        }
    }
}
