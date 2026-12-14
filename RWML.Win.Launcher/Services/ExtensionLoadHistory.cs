using System.IO;
using System.Text.Json;
using Rwml.Win.Core.Extensions;

namespace Rwml.Win.Launcher.Services;

internal enum LoadState { Unknown, Passed, Failed }

internal sealed class ExtensionLoadHistory
{
    private readonly string _path;
    private readonly Action<string> _log;
    private readonly Dictionary<string, bool> _results = new(StringComparer.Ordinal);

    public ExtensionLoadHistory(string directory, Action<string> log)
    {
        _path = Path.Combine(directory, "rwml-win-extension-results.json");
        _log = log;
        try
        {
            if (File.Exists(_path))
                _results = JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(_path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log("Cannot read extension results: " + ex.Message);
        }
    }

    public static bool Enabled(ExtensionEntry entry) => entry.Valid && entry.Enabled && entry.VersionSelected;

    public static string Key(ExtensionEntry entry)
    {
        var key = $"{entry.Id}|{entry.Version}|{entry.Source}";
        if (entry.Source is null) return key;
        var file = new FileInfo(entry.Source);
        try
        {
            return file.Exists ? $"{key}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : key;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return key; }
    }

    public LoadState State(ExtensionEntry entry)
    {
        if (!entry.Valid) return LoadState.Failed;
        if (!Enabled(entry)) return LoadState.Unknown;
        if (!string.IsNullOrEmpty(entry.Problem)) return LoadState.Failed;
        return !_results.TryGetValue(Key(entry), out var passed) ? LoadState.Unknown
            : passed ? LoadState.Passed : LoadState.Failed;
    }

    public void Record(IEnumerable<(ExtensionEntry Entry, string Key)> snapshot,
        IReadOnlyList<string> loaded, IReadOnlyList<string> problems, bool completed)
    {
        foreach (var (entry, key) in snapshot)
        {
            if (!Enabled(entry)) continue;
            if (problems.Any(message => message.StartsWith(entry.Id + ":", StringComparison.Ordinal)
                || message.Contains("{" + entry.Id + "=", StringComparison.Ordinal)
                || message.Contains(", " + entry.Id + "=", StringComparison.Ordinal)
                || (entry.FileName.Length > 0 && message.Contains(entry.FileName, StringComparison.OrdinalIgnoreCase))))
                _results[key] = false;
            else if (loaded.Contains(entry.Id!) || (completed && loaded.Count == 0 && problems.Count == 0))
                _results[key] = true;
        }
        try
        {
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_results));
            File.Move(_path + ".tmp", _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log("Cannot save extension results: " + ex.Message);
        }
    }
}
