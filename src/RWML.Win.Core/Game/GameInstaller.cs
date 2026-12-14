using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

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

    private static readonly string[] GameProcesses = { "Rusted Warfare", "Rusted Warfare - 64" };

    /// <summary>RWML version written to <c>rwml-install.json</c>.</summary>
    public static string Version
    {
        get
        {
            var version = typeof(GameInstaller).Assembly.GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    public static InstallOutcome Install(string directory, string payloadPath,
        string? runtimeArchivePath, Action<string>? log)
    {
        if (!Environment.Is64BitOperatingSystem)
        {
            throw new InvalidOperationException("RWML requires 64-bit Windows.");
        }

        GameLocator.VerifyInstallation(directory);
        EnsureGameStopped();
        ValidatePayload(payloadPath);

        var payloadHash = Sha256(payloadPath);
        var bundledRuntime = false;
        if (runtimeArchivePath is not null)
        {
            JavaRuntime.InstallBundled(directory, runtimeArchivePath,
                JavaRuntime.RequiredFeatureVersion, log);
            bundledRuntime = true;
        }

        var target = Path.Combine(directory, JarName);
        var installedHash = Sha256(target);
        if (string.Equals(payloadHash, installedHash, StringComparison.OrdinalIgnoreCase))
        {
            log?.Invoke("The current version is already installed; nothing was replaced.");
            var current = new InstallOutcome
            {
                GameDirectory = directory,
                Version = Version,
                InstalledSha256 = installedHash,
                OriginalBackedUp = File.Exists(Path.Combine(directory, BackupName)),
                AlreadyCurrent = true,
                BundledRuntime = bundledRuntime,
            };
            InstallState.Create(current.Version, current.InstalledSha256, current.BundledRuntime,
                current.OriginalBackedUp).Write(directory);
            return current;
        }

        var backup = Path.Combine(directory, BackupName);
        var backedUp = File.Exists(backup);
        if (!backedUp && !IsRwmlJar(target))
        {
            File.Copy(target, backup, false);
            backedUp = true;
            log?.Invoke("Backed up the original game-lib.jar.");
        }

        var staged = Path.Combine(directory, JarName + ".new");
        try
        {
            File.Copy(payloadPath, staged, true);
            if (File.Exists(target))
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
            Version = Version,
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

    public static bool Restore(string directory, Action<string>? log)
    {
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

        EnsureGameStopped();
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

    public static void EnsureGameStopped()
    {
        foreach (var name in GameProcesses)
        {
            if (Process.GetProcessesByName(name).Length > 0)
            {
                throw new InvalidOperationException("The game is running. Exit the game first.");
            }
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
