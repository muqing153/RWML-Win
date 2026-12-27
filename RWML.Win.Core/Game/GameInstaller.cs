using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Rwml.Win.Core.Launch;

namespace Rwml.Win.Core.Game;

/// <summary>Result of replacing the game's engine jar.</summary>
public sealed class InstallOutcome
{
    public required string GameDirectory { get; init; }

    public required string Version { get; init; }

    public required string InstalledSha256 { get; init; }

    public bool OriginalBackedUp { get; init; }

    public bool AlreadyCurrent { get; init; }

    public bool BundledRuntime { get; init; }
}


/// <summary>
/// Replaces <c>game-lib.jar</c> with the chosen RWML build and keeps a vanilla backup. This is a
/// byte-for-byte port of the original installer's behavior, with the payload supplied by the
/// caller (local file or verified GitHub download).
/// </summary>
public static class GameInstaller
{
    public const string JarName = GameLocator.JarName;
    public const string BackupName = JarName + ".original";
    public const string Marker = "io/github/rwml/desktop/DesktopRuntime.class";

    /// <summary>
    /// Process names that can belong to the vanilla 32/64-bit entry points. Windows reports the
    /// backed-up binaries under their full file name (the <c>.rwml-original</c> suffix is the
    /// extension), while the wrapper keeps the bare name.
    /// </summary>
    private static readonly string[] GameProcesses =
    {
        "Rusted Warfare",
        "Rusted Warfare.exe",
        "Rusted Warfare - 64",
        "Rusted Warfare.exe.rwml-original",
        "Rusted Warfare - 64.exe.rwml-original",
    };

    public static InstallOutcome Install(string directory, GamePayload payload,
        string? runtimeArchivePath, Action<string>? log)
    {
        if (!Environment.Is64BitOperatingSystem)
        {
            throw new InvalidOperationException("RWML requires 64-bit Windows.");
        }

        var rwx = RwxGame.IsDirectory(directory);
        using var reservation = rwx ? GameInstance.Reserve(directory) : null;
        if (rwx)
        {
            GameInstance.CheckExisting(directory, log);
            RwxGame.ReadLayout(directory);
        }
        else GameLocator.VerifyInstallation(directory);
        EnsureGameStopped(directory);
        ValidatePayload(payload.Path);

        // The engine version is the version carried by the jar being installed, not this launcher's.
        var engineVersion = EngineVersionOf(payload);
        var payloadHash = Sha256(payload.Path);
        var bundledRuntime = false;
        if (runtimeArchivePath is not null)
        {
            JavaRuntime.InstallBundled(directory, runtimeArchivePath,
                JavaRuntime.RequiredFeatureVersion, log);
            bundledRuntime = true;
        }

        var target = EnginePath(directory);
        if (rwx && File.Exists(target) && !IsRwmlJar(target))
            throw new IOException("Cannot replace an unrelated file: " + target);
        var installedHash = Sha256(target);
        if (string.Equals(payloadHash, installedHash, StringComparison.OrdinalIgnoreCase))
        {
            log?.Invoke("The current version is already installed; nothing was replaced.");
            var current = new InstallOutcome
            {
                GameDirectory = directory,
                Version = engineVersion,
                InstalledSha256 = installedHash,
                OriginalBackedUp = !rwx && File.Exists(Path.Combine(directory, BackupName)),
                AlreadyCurrent = true,
                BundledRuntime = bundledRuntime,
            };
            InstallState.Create(current.Version, current.InstalledSha256, current.BundledRuntime,
                current.OriginalBackedUp).Write(directory);
            return current;
        }

        var backup = Path.Combine(directory, BackupName);
        var backedUp = !rwx && File.Exists(backup);
        if (!rwx && !backedUp && !IsRwmlJar(target))
        {
            File.Copy(target, backup, false);
            backedUp = true;
            log?.Invoke("Backed up the original game-lib.jar.");
        }

        var staged = target + ".new-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(payload.Path, staged);
            if (rwx && Sha256(staged) != payloadHash)
                throw new IOException("RWML payload changed during installation.");
            if (rwx)
            {
                File.Move(staged, target, overwrite: true);
            }
            else if (File.Exists(target))
            {
                try
                {
                    File.Replace(staged, target, null);
                }
                catch (IOException)
                {
                    // Some file systems do not support Replace; fall back to an overwrite.
                    File.Copy(staged, target, true);
                    SafeDelete(staged);
                }
            }
            else
            {
                File.Move(staged, target);
            }
        }
        catch (UnauthorizedAccessException)
        {
            SafeDelete(staged);
            throw new IOException("No write permission. Close the game and run setup as administrator.");
        }
        catch (IOException)
        {
            SafeDelete(staged);
            throw;
        }

        var result = new InstallOutcome
        {
            GameDirectory = directory,
            Version = engineVersion,
            InstalledSha256 = Sha256(target),
            OriginalBackedUp = backedUp,
            BundledRuntime = bundledRuntime,
        };
        if (!string.Equals(result.InstalledSha256, payloadHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The written file failed verification; installation is incomplete.");
        }

        InstallState.Create(result.Version, result.InstalledSha256, result.BundledRuntime,
            result.OriginalBackedUp).Write(directory);
        log?.Invoke("Installed RWML " + result.Version + ".");
        return result;
    }

    /// <summary>
    /// Reads the engine version straight from the jar being installed, falling back to the payload's
    /// declared version (for example a GitHub release tag) and finally to "unknown".
    /// </summary>
    private static string EngineVersionOf(GamePayload payload)
    {
        var detected = JarVersion.Read(payload.Path);
        if (detected.Length > 0)
        {
            return detected;
        }

        return string.IsNullOrWhiteSpace(payload.Version) ? JarVersion.Unknown : payload.Version.Trim();
    }

    public static bool Restore(string directory, Action<string>? log)
    {
        if (RwxGame.IsDirectory(directory))
        {
            RestoreOriginalEngine(directory, log);
            return true;
        }
        if (!GameLocator.IsGameDirectory(directory))
        {
            throw new InvalidOperationException(
                "The selected directory has no game-lib.jar or game executable.");
        }

        var backup = Path.Combine(directory, BackupName);
        if (!File.Exists(backup))
        {
            throw new InvalidOperationException("The original backup game-lib.jar.original was not found.");
        }

        EnsureGameStopped(directory);
        var target = Path.Combine(directory, JarName);
        try
        {
            File.Copy(backup, target, true);
        }
        catch (UnauthorizedAccessException)
        {
            throw new IOException("No write permission. Close the game and run setup as administrator.");
        }

        log?.Invoke("Restored the original game-lib.jar.");
        JavaRuntime.RemoveBundled(directory, log);
        return true;
    }

    public static void RestoreOriginalEngine(string directory, Action<string>? log)
    {
        using var gameLock = GameInstance.Reserve(directory);
        GameInstance.CheckExisting(directory, log);
        if (!HasRwmlEngine(directory)) return;
        if (RwxGame.IsDirectory(directory))
        {
            File.Delete(EnginePath(directory));
            SafeDelete(RwxGame.Bootstrap(directory));
            SafeDelete(InstallState.PathFor(directory));
            log?.Invoke("Removed RWML. RWX.exe is unchanged.");
            return;
        }

        var backup = Path.Combine(directory, BackupName);
        var target = Path.Combine(directory, JarName);
        var staged = target + ".restore-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(backup, staged);
            using (var archive = ZipFile.OpenRead(staged))
            {
                if (archive.GetEntry(Marker) is not null
                    || archive.GetEntry("com/corrodinggames/rts/java/Main.class") is not { Length: > 0 })
                    throw new InvalidDataException("The backup is not the original game engine.");
            }

            File.Move(staged, target, overwrite: true);
            log?.Invoke("Restored the original game-lib.jar.");
        }
        finally
        {
            SafeDelete(staged);
        }
    }

    public static string EnginePath(string directory) =>
        Path.Combine(directory, RwxGame.IsDirectory(directory) ? RwxGame.Engine : JarName);

    public static bool HasRwmlEngine(string directory) => IsRwmlJar(EnginePath(directory));

    public static bool IsRwmlJar(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            using var archive = ZipFile.OpenRead(path);
            return archive.GetEntry(Marker) is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void ValidatePayload(string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException("The RWML payload game-lib.jar was not found.");
        }

        try
        {
            using var archive = ZipFile.OpenRead(path);
            if (archive.GetEntry(Marker) is null)
            {
                throw new InvalidOperationException("The payload is not an RWML game-lib.jar build.");
            }
        }
        catch (InvalidDataException)
        {
            throw new InvalidOperationException("The payload game-lib.jar is damaged.");
        }
    }

    public static string Sha256(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return string.Empty;
        }

        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// Rejects an install while this game directory's binaries are running. The RWML wrapper
    /// shares the executable name with the game and a quick launcher window is harmless, so
    /// process name alone is not enough: the path decides whether it is the wrapper, the game, or
    /// an unrelated copy in another directory.
    /// </summary>
    public static void EnsureGameStopped(string? directory = null)
    {
        var root = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory);
        foreach (var name in GameProcesses)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId)
                    {
                        continue;
                    }

                    var path = TryProcessPath(process);
                    if (root is not null && path is not null)
                    {
                        if (!IsInside(root, path))
                        {
                            // A different installation; it holds no handle on this directory.
                            continue;
                        }

                        if (IsLauncher(path))
                        {
                            // The wrapper does not open the engine jar, so replacing files is safe.
                            continue;
                        }
                    }

                    throw new InvalidOperationException("The game is running. Exit the game first.");
                }
            }
        }
    }

    private static bool IsLauncher(string path)
    {
        var file = Path.GetFileName(path);
        return string.Equals(file, GameLocator.MaximumExecutable, StringComparison.OrdinalIgnoreCase)
               || string.Equals(file, GameLocator.Executable, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInside(string root, string path)
    {
        var full = Path.GetFullPath(path);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
               || string.Equals(full, root, StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryProcessPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception)
        {
            // Elevated or protected processes deny module access; treat the path as unknown.
            return null;
        }
    }

    public static string DescribeGameProcesses() => string.Join(", ", GameProcesses);

    private static void SafeDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // A leftover staging file is harmless; the next run overwrites it.
        }
    }

    /// <summary>Formats the state file exactly like the original installer (for tests).</summary>
    public static string FormatState(InstallOutcome outcome, DateTime utcNow)
    {
        var state = new StringBuilder();
        state.Append("{\n");
        state.Append("  \"version\": \"").Append(Escape(outcome.Version)).Append("\",\n");
        state.Append("  \"installedAt\": \"").Append(utcNow.ToString("o")).Append("\",\n");
        state.Append("  \"sha256\": \"").Append(Escape(outcome.InstalledSha256)).Append("\",\n");
        state.Append("  \"runtime\": \"").Append(outcome.BundledRuntime ? "bundled" : "system").Append("\",\n");
        state.Append("  \"originalBackup\": ").Append(outcome.OriginalBackedUp ? "true" : "false").Append('\n');
        state.Append("}\n");
        return state.ToString();
    }

    private static string Escape(string value) =>
        (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
}
