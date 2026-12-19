using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.PortableExecutable;
using Rwml.Win.Core.Launch;

namespace Rwml.Win.Core.Game;

/// <summary>Current state of one game directory for the installer UI and CLI.</summary>
public sealed record SetupStatus(
    string GameDirectory,
    string? InstalledVersion,
    bool GameInstalled,
    bool EntryInstalled,
    bool JavaInstalled,
    string? SystemJavaHome = null)
{
    public bool Installed => GameInstalled && EntryInstalled;
}

/// <summary>Result of the wrapper + engine installation.</summary>
public sealed class SetupOutcome
{
    public required InstallOutcome Engine { get; init; }

    public required string LauncherVersion { get; init; }

    public required bool EntryInstalled { get; init; }

    public bool Repaired { get; init; }
}

/// <summary>
/// Installs the standalone Windows wrapper. The launcher itself becomes the game executable:
/// <c>Rusted Warfare.exe</c> and <c>Rusted Warfare - 64.exe</c> are replaced with the launcher (the
/// originals are kept as <c>.rwml-original</c>) so Steam starts the WPF launcher directly. The
/// RWML engine jar is installed next to it. Restore reverses all of it without touching extensions
/// or saves.
/// </summary>
public static class SetupService
{
    public const string LauncherResource = "rwmlpayload.launcher.zip";
    public const string PayloadExecutableName = "RWML.Launcher.exe";
    public const string EntryBackupName = GameLocator.ExecutableBackup;
    public const string MaximumEntryBackupName = GameLocator.MaximumExecutableBackup;

    /// <summary>Launcher folder used by older wrapper builds; removed on install and restore.</summary>
    public const string LegacyLauncherDirectoryName = "rwml-win";

    public static string Version => AppInfo.SoftwareVersion;

    public static string EntryBackupPath(string gameDirectory) =>
        Path.Combine(gameDirectory, EntryBackupName);

    public static string MaximumEntryBackupPath(string gameDirectory) =>
        Path.Combine(gameDirectory, MaximumEntryBackupName);

    public static string LegacyLauncherDirectory(string gameDirectory) =>
        Path.Combine(gameDirectory, LegacyLauncherDirectoryName);

    public static bool HasPayload(Assembly? assembly = null) =>
        Resource(assembly ?? PayloadAssembly(), LauncherResource) is not null;

    /// <summary>
    /// The setup executable carries the payload. Falling back to the executing assembly would
    /// look inside this library, where no resources exist.
    /// </summary>
    private static Assembly PayloadAssembly() =>
        Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

    public static SetupStatus Inspect(string gameDirectory)
    {
        var state = InstallState.Read(gameDirectory);
        return new SetupStatus(
            gameDirectory,
            state?.Version,
            GameLocator.IsGameDirectory(gameDirectory) && GameInstaller.IsRwmlJar(
                Path.Combine(gameDirectory, GameLocator.JarName)),
            HasEntry(gameDirectory),
            JavaRuntime.BundledHome(gameDirectory) is not null,
            JavaRuntime.BestSystemHome());
    }

    /// <summary>
    /// True when every launch entry point Steam and the desktop shortcut can use is the wrapper:
    /// the 64-bit executable must be the launcher, and the 32-bit one must either be absent or the
    /// launcher as well.
    /// </summary>
    public static bool HasEntry(string gameDirectory)
    {
        var executable32 = Path.Combine(gameDirectory, GameLocator.Executable);
        var executable64 = Path.Combine(gameDirectory, GameLocator.MaximumExecutable);
        var wrapped32 = IsWrapper(executable32);
        var wrapped64 = IsWrapper(executable64);
        return (wrapped32 || wrapped64)
            && (wrapped32 || !File.Exists(executable32))
            && (wrapped64 || !File.Exists(executable64));
    }

    public static IReadOnlyList<string> ReplacedEntries(string gameDirectory) =>
        new[] { GameLocator.Executable, GameLocator.MaximumExecutable }
            .Select(name => Path.Combine(gameDirectory, name))
            .Where(IsWrapper)
            .ToArray();

    /// <summary>Restores replaced executables using their original backups.</summary>
    public static void RestoreOriginalEntries(string gameDirectory, Action<string>? log = null)
    {
        var directory = Path.GetFullPath(gameDirectory);
        if (!GameLocator.IsGameDirectory(directory))
            throw new InvalidOperationException("The selected directory is not a Rusted Warfare installation.");

        using var gameLock = GameInstance.Reserve(directory);
        GameInstance.CheckExisting(directory, log);

        var targets = ReplacedEntries(directory);
        foreach (var target in targets)
        {
            var backup = target + ".rwml-original";
            if (!IsOriginalEntryBackup(backup))
                throw new IOException("The original game executable backup is missing or invalid: " + backup);
        }

        var written = new List<EntryTarget>();
        try
        {
            foreach (var target in targets)
            {
                ReplaceEntryWithSnapshot(target + ".rwml-original", target, written, log);
                log?.Invoke("Restored " + Path.GetFileName(target) + ".");
            }

            if (ReplacedEntries(directory).Count > 0)
                throw new IOException("A game executable is still replaced in " + directory);

            DiscardEntrySnapshots(written);
        }
        catch
        {
            RollbackEntry(written, log);
            throw;
        }
    }

    private static bool IsOriginalEntryBackup(string path)
    {
        if (!File.Exists(path) || IsWrapper(path)) return false;

        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new PEReader(stream);
            var headers = reader.PEHeaders;
            return headers.PEHeader is not null && headers.IsExe;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    /// <summary>Installs the wrapper entry point and then the engine jar.</summary>
    public static SetupOutcome Install(string gameDirectory, GamePayload payload,
        Assembly? assembly = null, Action<string>? log = null)
    {
        var directory = Path.GetFullPath(gameDirectory);
        GameLocator.VerifyInstallation(directory);
        GameInstaller.EnsureGameStopped(directory);
        GameInstaller.ValidatePayload(payload.Path);

        var payloadAssembly = assembly ?? PayloadAssembly();
        var written = new List<EntryTarget>();
        try
        {
            InstallEntry(payloadAssembly, directory, written, log);

            var engine = GameInstaller.Install(directory, payload, null, log);
            RemoveLegacyLauncher(directory, log);
            WrapperState.Create(Version, JavaRuntime.BundledHome(directory) is not null)
                .Write(directory);
            DiscardEntrySnapshots(written);
            log?.Invoke("Installed RWML for Windows " + Version + ".");

            return new SetupOutcome
            {
                Engine = engine,
                LauncherVersion = Version,
                EntryInstalled = true,
            };
        }
        catch
        {
            // A failed install must never leave Steam pointing at a launcher without the engine.
            RollbackEntry(written, log);
            throw;
        }
    }

    /// <summary>Writes the launcher entry point again without replacing the engine jar.</summary>
    public static SetupOutcome Repair(string gameDirectory, Assembly? assembly = null,
        Action<string>? log = null) =>
        WriteLauncher(gameDirectory, assembly, log, repair: true);

    /// <summary>Installs the launcher entry points while preserving the game and runtime files.</summary>
    public static SetupOutcome InstallLauncher(string gameDirectory, Assembly? assembly = null,
        Action<string>? log = null) =>
        WriteLauncher(gameDirectory, assembly, log, repair: false);

    private static SetupOutcome WriteLauncher(string gameDirectory, Assembly? assembly,
        Action<string>? log, bool repair)
    {
        var directory = Path.GetFullPath(gameDirectory);
        if (!GameLocator.IsGameDirectory(directory))
        {
            throw new InvalidOperationException("The selected directory is not a Rusted Warfare installation.");
        }

        GameInstaller.EnsureGameStopped(directory);
        var payloadAssembly = assembly ?? PayloadAssembly();
        var engine = new InstallOutcome
        {
            GameDirectory = directory,
            Version = InstallState.Read(directory)?.Version ?? string.Empty,
            InstalledSha256 = GameInstaller.Sha256(Path.Combine(directory, GameLocator.JarName)),
            OriginalBackedUp = File.Exists(Path.Combine(directory, GameInstaller.BackupName)),
            BundledRuntime = JavaRuntime.BundledHome(directory) is not null,
        };
        var written = new List<EntryTarget>();
        try
        {
            InstallEntry(payloadAssembly, directory, written, log);
            if (repair)
            {
                RemoveLegacyLauncher(directory, log);
            }
            WrapperState.Create(Version, engine.BundledRuntime).Write(directory);
            DiscardEntrySnapshots(written);
            log?.Invoke((repair ? "Repaired" : "Installed") + " RWML for Windows launcher " + Version + ".");
            return new SetupOutcome
            {
                Engine = engine,
                LauncherVersion = Version,
                EntryInstalled = true,
                Repaired = repair,
            };
        }
        catch
        {
            RollbackEntry(written, log);
            throw;
        }
    }

    /// <summary>Restores the vanilla jar and executables and removes the wrapper metadata.</summary>
    public static bool Restore(string gameDirectory, Action<string>? log = null)
    {
        var directory = Path.GetFullPath(gameDirectory);
        if (!Directory.Exists(directory))
        {
            throw new InvalidOperationException("The selected game directory does not exist.");
        }

        GameInstaller.EnsureGameStopped(directory);
        var backupJar = Path.Combine(directory, GameInstaller.BackupName);
        if (File.Exists(backupJar))
        {
            try
            {
                File.Copy(backupJar, Path.Combine(directory, GameLocator.JarName), true);
                log?.Invoke("Restored the original game-lib.jar.");
            }
            catch (UnauthorizedAccessException)
            {
                throw new IOException("No write permission. Close the game and run setup as administrator.");
            }
        }
        else
        {
            log?.Invoke("No game-lib.jar.original backup was found; the engine jar was left unchanged.");
        }

        var entryRestored = true;
        foreach (var pair in new[]
                 {
                     (Name: GameLocator.MaximumExecutable, Backup: MaximumEntryBackupName),
                     (Name: GameLocator.Executable, Backup: EntryBackupName),
                 })
        {
            var executable = Path.Combine(directory, pair.Name);
            var backupExe = Path.Combine(directory, pair.Backup);
            if (File.Exists(backupExe))
            {
                try
                {
                    ReplaceEntryFile(backupExe, executable, log);
                    log?.Invoke("Restored the original " + pair.Name + ".");
                }
                catch (UnauthorizedAccessException)
                {
                    throw new IOException(
                        "No write permission. Close the game and run setup as administrator.");
                }
            }
            else if (IsWrapper(executable))
            {
                entryRestored = false;
                log?.Invoke("The original " + pair.Name
                            + " backup is missing; Steam still points at the wrapper.");
            }
        }

        RemoveLegacyLauncher(directory, log);
        TryDelete(WrapperState.PathFor(directory));
        JavaRuntime.RemoveBundled(directory, log);
        log?.Invoke("The Windows wrapper was removed. Extensions and saves were kept.");
        return entryRestored;
    }

    /// <summary>True when the file is this wrapper (launcher or an older shim build).</summary>
    public static bool IsWrapper(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            return false;
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(executable);
            return string.Equals(info.ProductName, "RWML for Windows", StringComparison.OrdinalIgnoreCase)
                || (string.Equals(info.ProductName, "RWML-Win", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(info.FileDescription, "RWML.Launcher", StringComparison.OrdinalIgnoreCase))
                || string.Equals(info.FileDescription, "RWML for Windows", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private sealed record EntryTarget(string Executable, string Snapshot);

    /// <summary>
    /// Writes <paramref name="source"/> over <paramref name="target"/>. A running launcher keeps
    /// its image locked against overwrite but allows a rename, so move it aside and write the new
    /// binary; the stale image is removed once the process has exited or on a later install.
    /// </summary>
    private static void ReplaceEntryFile(string source, string target, Action<string>? log)
    {
        ClearStaleEntries(target);

        try
        {
            File.Copy(source, target, true);
            return;
        }
        catch (IOException)
        {
            // The launcher window is probably open and holds its executable mapped.
        }

        var stale = target + ".rwml-stale-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.Move(target, stale, false);
        }
        catch (IOException failure)
        {
            throw new IOException(
                "The launcher executable is in use. Close the RWML launcher window and run setup again.",
                failure);
        }

        try
        {
            File.Copy(source, target, false);
        }
        catch
        {
            TryDelete(target);
            File.Move(stale, target, false);
            throw;
        }

        log?.Invoke("Replaced the running launcher; restart it to use the new version.");
        TryDelete(stale);
    }

    private static void ClearStaleEntries(string target)
    {
        try
        {
            var directory = Path.GetDirectoryName(target);
            if (directory is null)
            {
                return;
            }

            foreach (var stale in Directory.GetFiles(directory,
                         Path.GetFileName(target) + ".rwml-stale-*"))
            {
                TryDelete(stale);
            }
        }
        catch (Exception)
        {
            // Leftovers of an earlier update are harmless; the next install retries.
        }
    }

    /// <summary>
    /// Replaces every native launcher that exists with this wrapper and keeps the originals as
    /// <c>.rwml-original</c>. Steam launches <c>Rusted Warfare.exe</c> while the desktop shortcut
    /// and 64-bit players launch <c>Rusted Warfare - 64.exe</c>; both must be covered so the Swing
    /// launcher never appears.
    /// </summary>
    private static void InstallEntry(Assembly assembly, string directory, List<EntryTarget> written,
        Action<string>? log) =>
        InstallEntry(ExtractPayloadExecutable(assembly), directory, written, log);

    private static void InstallEntry(byte[] bytes, string directory, List<EntryTarget> written,
        Action<string>? log)
    {
        var targets = new List<string>();
        foreach (var name in new[] { GameLocator.Executable, GameLocator.MaximumExecutable })
        {
            var path = Path.Combine(directory, name);
            if (File.Exists(path))
            {
                targets.Add(path);
            }
        }

        if (targets.Count == 0)
        {
            throw new InvalidOperationException(
                "The game executable was not found: " + Path.Combine(directory, GameLocator.Executable));
        }

        foreach (var executable in targets)
        {
            var backup = executable + ".rwml-original";
            var suffix = Guid.NewGuid().ToString("N");
            if (!IsWrapper(executable) && !File.Exists(backup))
            {
                File.Copy(executable, backup, false);
                log?.Invoke("Backed up " + Path.GetFileName(executable) + ".");
            }

            var staged = executable + ".rwml-new-" + suffix;
            try
            {
                File.WriteAllBytes(staged, bytes);
                if (!IsWrapper(staged))
                {
                    throw new InvalidOperationException(
                        "The embedded Windows launcher is damaged; installation was aborted.");
                }

                ReplaceEntryWithSnapshot(staged, executable, written, log);
            }
            finally
            {
                TryDelete(staged);
            }
        }

        log?.Invoke("Installed the Windows launcher as the game executable.");
    }

    private static void ReplaceEntryWithSnapshot(string source, string executable, List<EntryTarget> written,
        Action<string>? log)
    {
        var snapshot = executable + ".rwml-previous-" + Guid.NewGuid().ToString("N");
        File.Copy(executable, snapshot, false);
        written.Add(new EntryTarget(executable, snapshot));
        ReplaceEntryFile(source, executable, log);
    }

    private static void RollbackEntry(IReadOnlyList<EntryTarget> written, Action<string>? log)
    {
        foreach (var item in written.Reverse())
        {
            try
            {
                ReplaceEntryFile(item.Snapshot, item.Executable, log);
                TryDelete(item.Snapshot);
            }
            catch (Exception)
            {
                log?.Invoke("Could not restore " + Path.GetFileName(item.Executable)
                    + " automatically. Previous file: " + item.Snapshot);
            }
        }
    }

    private static void DiscardEntrySnapshots(IEnumerable<EntryTarget> written)
    {
        foreach (var item in written) TryDelete(item.Snapshot);
    }

    private static void RemoveLegacyLauncher(string directory, Action<string>? log)
    {
        var legacy = LegacyLauncherDirectory(directory);
        if (!Directory.Exists(legacy))
        {
            return;
        }

        try
        {
            Directory.Delete(legacy, true);
            log?.Invoke("Removed the old rwml-win launcher folder.");
        }
        catch (Exception)
        {
            log?.Invoke("The old rwml-win folder is in use; close the launcher and delete it manually.");
        }
    }

    private static byte[] ExtractPayloadExecutable(Assembly assembly)
    {
        using var archiveStream = Resource(assembly, LauncherResource)
            ?? throw new InvalidOperationException(
                "This setup build has no launcher payload. Rebuild setup after publishing the launcher.");
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = archive.Entries.FirstOrDefault(item =>
                        item.Name.Equals(PayloadExecutableName, StringComparison.OrdinalIgnoreCase))
                    ?? archive.Entries.FirstOrDefault(item =>
                        item.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            throw new InvalidOperationException(
                "The launcher payload does not contain " + PayloadExecutableName + ".");
        }

        using var input = entry.Open();
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static Stream? Resource(Assembly assembly, string name) =>
        assembly.GetManifestResourceStream(name);

    private static void TryDelete(string path)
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
}
