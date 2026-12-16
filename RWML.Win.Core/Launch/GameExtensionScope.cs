using System.Text.Json;
using Rwml.Win.Core.Config;

namespace Rwml.Win.Core.Launch;

/// <summary>Supplies the engine's fixed extensions directory with a per-launch snapshot.</summary>
public sealed class GameExtensionScope : IDisposable
{
    private const string WorkName = ".rwml-win-extensions";
    private const string MarkerName = "transaction";
    private readonly string _working;
    private readonly string _active;
    private readonly string _staged;
    private readonly string _local;
    private readonly string _marker;
    private readonly string _manifest;

    private GameExtensionScope(string gameDirectory)
    {
        _working = Path.Combine(gameDirectory, WorkName);
        _active = Path.Combine(gameDirectory, "extensions");
        _staged = Path.Combine(_working, "staged");
        _local = Path.Combine(_working, "local");
        _marker = Path.Combine(_working, MarkerName);
        _manifest = Path.Combine(_working, "snapshot.json");
    }

    public static string LocalDirectory(string gameDirectory)
    {
        var scope = new GameExtensionScope(gameDirectory);
        var isStaged = File.Exists(scope._marker) && !Directory.Exists(scope._staged);
        return isStaged || Directory.Exists(scope._local) ? scope._local : scope._active;
    }

    internal static GameExtensionScope? Prepare(string directory, bool useGlobal, CancellationToken cancellationToken)
    {
        var scope = new GameExtensionScope(directory);
        scope.Dispose();
        if (!useGlobal) return null;

        Directory.CreateDirectory(scope._working);
        if (Directory.EnumerateFileSystemEntries(scope._working).Any())
            throw new IOException("The launcher extension staging directory is occupied: " + scope._working);

        Directory.CreateDirectory(scope._staged);
        File.WriteAllText(scope._marker, string.Empty);
        try
        {
            var global = LauncherSettings.GlobalExtensionDirectory;
            if (Directory.Exists(global))
            {
                foreach (var archive in Directory.EnumerateFiles(global, "*.jar"))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Copy(archive, Path.Combine(scope._staged, Path.GetFileName(archive)));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var stamps = Directory.EnumerateFiles(scope._staged).ToDictionary(
                file => Path.GetFileName(file), file => FileStamp.Read(file), StringComparer.OrdinalIgnoreCase);
            File.WriteAllText(scope._manifest, JsonSerializer.Serialize(stamps));
            if (Directory.Exists(scope._active)) Directory.Move(scope._active, scope._local);
            Directory.Move(scope._staged, scope._active);
            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        var restored = Path.Combine(_working, "restored");
        if (!File.Exists(_marker) && !File.Exists(restored)) return;

        // A missing staged directory means it was moved into the engine's launch path.
        if (File.Exists(_marker))
        {
            if (!Directory.Exists(_staged) && Directory.Exists(_active))
                Directory.Move(_active, _staged);
            if (Directory.Exists(_local)) Directory.Move(_local, _active);
            File.Move(_marker, restored);
        }

        if (Directory.Exists(_staged)) CleanSnapshot();
        File.Delete(_manifest);
        File.Delete(restored);
        Directory.Delete(_working);
    }

    private void CleanSnapshot()
    {
        // With no manifest the snapshot never left the private staging directory.
        var preparing = !File.Exists(_manifest);
        Dictionary<string, FileStamp> stamps = new(StringComparer.OrdinalIgnoreCase);
        if (!preparing)
        {
            try
            {
                stamps = JsonSerializer.Deserialize<Dictionary<string, FileStamp>>(File.ReadAllText(_manifest)) ?? stamps;
            }
            catch (JsonException)
            {
                // An interrupted manifest write leaves the staged files available for recovery.
            }
        }

        foreach (var file in Directory.EnumerateFiles(_staged))
        {
            if (preparing || (stamps.TryGetValue(Path.GetFileName(file), out var stamp)
                && FileStamp.Read(file) == stamp && !File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)))
                File.Delete(file);
        }

        if (Directory.EnumerateFileSystemEntries(_staged).Any())
            Directory.Move(_staged, _active + ".rwml-win-recovered-" + Guid.NewGuid().ToString("N"));
        else
            Directory.Delete(_staged);
    }

    private readonly record struct FileStamp(long Length, DateTime LastWriteTimeUtc)
    {
        public static FileStamp Read(string path)
        {
            var info = new FileInfo(path);
            return new FileStamp(info.Length, info.LastWriteTimeUtc);
        }
    }
}
