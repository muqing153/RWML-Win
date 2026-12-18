using System.Text.Json;

namespace Rwml.Win.Core.Launch;

/// <summary>Recovers directory snapshots left by older versions of the launcher.</summary>
public sealed class GameExtensionScope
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

    internal static void Recover(string gameDirectory) => new GameExtensionScope(gameDirectory).Restore();

    private void Restore()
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
