using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Rwml.Win.Core.Extensions;

namespace Rwml.Win.Launcher.Services;

internal enum LoadState { Unknown, Passed, Failed }

internal sealed class ExtensionLoadHistory
{
    private readonly string _path;
    private readonly Action<string> _log;
    private volatile History _history = new(null, LoadState.Unknown, new(StringComparer.Ordinal));

    private sealed record History(string? Configuration, LoadState Result, Dictionary<string, bool> Archives);

    public ExtensionLoadHistory(string directory, Action<string> log)
    {
        _path = Path.Combine(directory, "rwml-win-extension-results.json");
        _log = log;
        try
        {
            if (!File.Exists(_path)) return;

            using var document = JsonDocument.Parse(File.ReadAllText(_path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty(nameof(History.Archives), out var archives)
                && archives.ValueKind == JsonValueKind.Object)
            {
                _history = root.Deserialize<History>() ?? _history;
            }
            else if (root.Deserialize<Dictionary<string, bool>>() is { } previous)
            {
                _history = _history with { Archives = previous };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log("Cannot read extension results: " + ex.Message);
        }
    }

    public static bool Enabled(ExtensionEntry entry) => entry.Valid && entry.Enabled && entry.VersionSelected;

    public static string Key(ExtensionEntry entry) =>
        $"{entry.Id}|{entry.Version}|{FileIdentity(entry.Source)}";

    private static string FileIdentity(string? path)
    {
        if (path is null) return string.Empty;
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? $"{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return path; }
    }

    public static string ConfigurationKey(IEnumerable<(ExtensionEntry Entry, string Key)> snapshot,
        string gameJar, string? resourcePack, IReadOnlyList<string> jvmOptions)
    {
        var configuration = new
        {
            Engine = FileIdentity(gameJar),
            ResourcePack = resourcePack,
            JvmOptions = jvmOptions,
            Extensions = snapshot.OrderBy(item => item.Key, StringComparer.Ordinal)
                .Select(item => new { item.Key, item.Entry.Enabled, item.Entry.VersionSelected }),
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(configuration)));
    }

    public LoadState ResultFor(string configuration)
    {
        var history = _history;
        return history.Configuration == configuration ? history.Result : LoadState.Unknown;
    }

    public LoadState State(ExtensionEntry entry)
    {
        if (!entry.Valid) return LoadState.Failed;
        if (!Enabled(entry)) return LoadState.Unknown;
        if (!string.IsNullOrEmpty(entry.Problem)) return LoadState.Failed;
        return !_history.Archives.TryGetValue(Key(entry), out var passed) ? LoadState.Unknown
            : passed ? LoadState.Passed : LoadState.Failed;
    }

    public void Record(string configuration, LoadState result,
        IEnumerable<(ExtensionEntry Entry, string Key)> snapshot,
        IReadOnlyList<string> loaded, IReadOnlyList<string> problems)
    {
        var archives = new Dictionary<string, bool>(_history.Archives, StringComparer.Ordinal);
        foreach (var (entry, key) in snapshot)
        {
            if (!Enabled(entry)) continue;
            if (problems.Any(message => message.StartsWith(entry.Id + ":", StringComparison.Ordinal)
                || message.Contains("{" + entry.Id + "=", StringComparison.Ordinal)
                || message.Contains(", " + entry.Id + "=", StringComparison.Ordinal)
                || (entry.FileName.Length > 0 && message.Contains(entry.FileName, StringComparison.OrdinalIgnoreCase))))
                archives[key] = false;
            else if (loaded.Contains(entry.Id!) || (result == LoadState.Passed && loaded.Count == 0))
                archives[key] = true;
        }
        var history = new History(configuration, result, archives);
        _history = history;
        try
        {
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(history));
            File.Move(_path + ".tmp", _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log("Cannot save extension results: " + ex.Message);
        }
    }
}
