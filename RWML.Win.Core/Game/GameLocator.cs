using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Rwml.Win.Core.Game;

/// <summary>
/// Finds Rusted Warfare installations without asking the user first. This mirrors the installer
/// that ships with RWML: Steam libraries, uninstall registry entries and the usual folders.
/// </summary>
public static partial class GameLocator
{
    public const string FolderName = "Rusted Warfare";
    public const string MaximumExecutable = "Rusted Warfare - 64.exe";
    public const string Executable = "Rusted Warfare.exe";
    public const string JarName = "game-lib.jar";

    /// <summary>Backup of the 32-bit native launcher created when the wrapper replaces it.</summary>
    public const string ExecutableBackup = Executable + ".rwml-original";

    /// <summary>Backup of the 64-bit native launcher created when the wrapper replaces it.</summary>
    public const string MaximumExecutableBackup = MaximumExecutable + ".rwml-original";

    private static readonly StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;

    public static IReadOnlyList<string> Candidates()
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

    /// <summary>Returns the first directory that looks like a complete installation.</summary>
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

    /// <summary>A directory qualifies when the engine jar and a game executable are both present.</summary>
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
    /// The executable the wrapper actually runs. When the wrapper replaced the native launchers the
    /// originals live next to them as <c>.rwml-original</c>; running the wrapper again would loop,
    /// so the 64-bit backup is preferred, then the untouched 64-bit launcher, then the 32-bit
    /// backup. The 32-bit launcher alone cannot run Java 25, so it is never chosen on its own.
    /// A missing backup yields an error instead of a recursive launch.
    /// </summary>
    public static string? PreferredExecutable(string directory)
    {
        var original = Path.Combine(directory, MaximumExecutableBackup);
        if (File.Exists(original))
        {
            return original;
        }

        var maximum = Path.Combine(directory, MaximumExecutable);
        if (File.Exists(maximum) && !SetupService.IsWrapper(maximum))
        {
            return maximum;
        }

        var backup32 = Path.Combine(directory, ExecutableBackup);
        return File.Exists(backup32) ? backup32 : null;
    }

    private static bool NonEmptyFile(string path) =>
        File.Exists(path) && new FileInfo(path).Length > 0;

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

    private static IEnumerable<string> Libraries(string steamRoot)
    {
        var libraries = new List<string> { steamRoot };
        var manifest = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(manifest))
        {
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
                            && IsGameDirectory(location))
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

    [GeneratedRegex("\"path\"\\s+\"(?<path>[^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex LibraryPath();
}
