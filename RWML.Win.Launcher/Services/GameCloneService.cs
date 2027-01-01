using System.IO;
using Rwml.Win.Core.Game;

namespace Rwml.Win.Launcher.Services;

/// <summary>
/// Creates an independent game profile while sharing large resources. Runtime data, engine files
/// and executables are copied; optional replay and extension directories are intentionally omitted.
/// </summary>
internal static class GameCloneService
{
    private static readonly HashSet<string> SharedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "assets",
        "res",
        "libs",
        "jvm",
        "jvm64",
    };

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "replays",
        "extensions",
        "extensions-backup",
    };

    internal static void Clone(string source, string target)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));

        if (!GameLocator.IsGameDirectory(source))
            throw new InvalidOperationException("The source folder is not a complete Rusted Warfare installation.");
        GameInstaller.EnsureGameStopped(source);
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException("The clone destination already exists: " + target);
        if (IsInside(target, source))
            throw new InvalidOperationException("The clone cannot be created inside the source game folder.");

        try
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.EnumerateFiles(source))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);

            foreach (var directory in Directory.EnumerateDirectories(source))
            {
                var name = Path.GetFileName(directory);
                if (SkippedDirectories.Contains(name))
                    continue;

                var destination = Path.Combine(target, name);
                if (SharedDirectories.Contains(name) && TryCreateDirectoryLink(destination, directory))
                    continue;

                CopyDirectory(directory, destination);
            }
        }
        catch
        {
            TryDelete(target);
            throw;
        }
    }

    // Older clones linked the entire mods tree to their source installation.
    internal static void DetachSharedMods(string game)
    {
        var mods = Path.Combine(game, "mods");
        if (new DirectoryInfo(mods).LinkTarget is null) return;
        var staged = mods + "." + Guid.NewGuid().ToString("N");
        var backup = staged + ".link";
        try
        {
            CopyDirectory(mods, staged);
            Directory.Move(mods, backup);
            try { Directory.Move(staged, mods); }
            catch
            {
                Directory.Move(backup, mods);
                throw;
            }
            Directory.Delete(backup);
        }
        finally { TryDelete(staged); }
    }

    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return Directory.Exists(link);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        foreach (var directory in Directory.EnumerateDirectories(source))
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
    }

    private static bool IsInside(string candidate, string parent)
    {
        var relative = Path.GetRelativePath(parent, candidate);
        return relative != "." && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Preserve the original clone error. The partially created directory can be removed manually.
        }
    }
}
