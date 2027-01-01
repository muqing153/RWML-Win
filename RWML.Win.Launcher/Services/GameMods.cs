using System.IO;
using System.Security.Cryptography;
using System.Text;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Localization;

namespace Rwml.Win.Launcher.Services;

internal sealed record ModItem(string Name, bool Enabled);

internal sealed class GameMods(string game)
{
    private readonly string _preferences = Path.Combine(game, "preferences.ini");
    internal string Folder => Path.Combine(game, "mods", "units");

    // Rusted Warfare keys modSettings by the exact filename, including case and extension.
    private static string Key(string name) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    private List<string> ReadSettings() => File.Exists(_preferences)
        ? File.ReadAllLines(_preferences, new UTF8Encoding(false, true)).ToList() : [];

    private static int SettingsStart(List<string> lines) =>
        lines.FindIndex(line => line.Trim() == "[settings]");

    private static int Find(List<string> lines, string key)
    {
        var start = SettingsStart(lines);
        if (start < 0) return -1;
        for (var i = start + 1; i < lines.Count && !lines[i].TrimStart().StartsWith('['); i++)
            if (lines[i].StartsWith(key + ":", StringComparison.Ordinal)) return i;
        return -1;
    }

    private static List<string> Entries(List<string> lines)
    {
        var index = Find(lines, "modSettings");
        return index < 0 ? [] : lines[index]["modSettings:".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    internal ModItem[] ListMods()
    {
        if (!Directory.Exists(Folder)) return [];
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries(ReadSettings()))
            if (entry.Split('|') is [_, var key, "disabled"]) disabled.Add(key);

        return Directory.EnumerateFiles(Folder).Where(LauncherSession.IsMod)
            .Select(path => Path.GetFileName(path)).Order(StringComparer.OrdinalIgnoreCase)
            .Select(name => new ModItem(name, !disabled.Contains(Key(name)))).ToArray();
    }

    private void CheckGame()
    {
        if (!GameLocator.IsSupportedDirectory(game)) throw new IOException(Strings.ThisFolderDoesNotContainGame);
        GameInstaller.EnsureGameStopped(game);
    }

    private string ModPath(string name)
    {
        if (string.IsNullOrEmpty(name) || !LauncherSession.IsMod(name)
            || !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
            throw new InvalidDataException(Strings.ModsHint);
        return Path.Combine(Folder, name);
    }

    private void SaveSettings(List<string> lines)
    {
        var temp = _preferences + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temp, lines);
            File.Move(temp, _preferences, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private bool RemoveSettings(string name)
    {
        var lines = ReadSettings();
        var entries = Entries(lines);
        var key = Key(name);
        if (entries.RemoveAll(entry => entry.Split('|') is [_, var id, _]
                && id.Equals(key, StringComparison.OrdinalIgnoreCase)) == 0)
            return false;

        var settings = Find(lines, "modSettings");
        if (settings < 0) return false;
        lines[settings] = "modSettings:" + string.Join(',', entries);
        SaveSettings(lines);
        return true;
    }

    private string? FindExistingPath(string name) => Directory.Exists(Folder)
        ? Directory.EnumerateFiles(Folder).FirstOrDefault(path =>
            string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase))
        : null;

    internal string[] FindExisting(string[] paths) => paths
        .Select(Path.GetFileName)
        .OfType<string>()
        .Where(LauncherSession.IsMod)
        .Select(FindExistingPath)
        .OfType<string>()
        .Select(path => Path.GetFileName(path))
        .OfType<string>()
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    internal void SetEnabled(string name, bool enabled)
    {
        CheckGame();
        if (!File.Exists(ModPath(name))) throw new FileNotFoundException(name);
        var lines = ReadSettings();
        if (SettingsStart(lines) < 0) lines.Insert(0, "[settings]");
        var entries = Entries(lines);
        var key = Key(name);
        var index = entries.FindIndex(entry => entry.Split('|') is [_, var id, _]
            && id.Equals(key, StringComparison.OrdinalIgnoreCase));
        // The first field is a diagnostic label. Avoid delimiters in new labels.
        var label = index >= 0 ? entries[index].Split('|')[0] : string.Concat(name.Where(char.IsLetterOrDigit).Take(12));
        var value = $"{label}|{key}|{(enabled ? "enabled" : "disabled")}";
        if (index < 0) entries.Add(value);
        else entries[index] = value;

        var settings = Find(lines, "modSettings");
        var row = "modSettings:" + string.Join(',', entries);
        if (settings < 0) lines.Insert(SettingsStart(lines) + 1, row);
        else lines[settings] = row;
        var version = Find(lines, "modSettingsVersion");
        if (version < 0) lines.Insert(SettingsStart(lines) + 1, "modSettingsVersion:1");
        else if (lines[version] == "modSettingsVersion:0") lines[version] = "modSettingsVersion:1";

        SaveSettings(lines);
    }

    internal void Delete(string name)
    {
        CheckGame();
        var target = ModPath(name);
        if (!File.Exists(target)) throw new FileNotFoundException(name);
        GameCloneService.DetachSharedMods(game);
        File.Delete(target);
        RemoveSettings(name);
    }

    internal List<string> Import(string[] paths, bool overwrite = false)
    {
        CheckGame();
        GameCloneService.DetachSharedMods(game);
        Directory.CreateDirectory(Folder);
        var errors = new List<string>();
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            try
            {
                if (!LauncherSession.IsMod(name)) throw new InvalidDataException(Strings.ModsHint);
                var existing = FindExistingPath(name);
                if (existing is not null && !overwrite) throw new IOException(Strings.ModsDuplicate);
                var target = existing ?? Path.Combine(Folder, name);
                var staged = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(path, staged);
                    File.Move(staged, target, overwrite);
                }
                finally { File.Delete(staged); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors.Add(name + " · " + ex.Message);
            }
        }
        return errors;
    }
}
