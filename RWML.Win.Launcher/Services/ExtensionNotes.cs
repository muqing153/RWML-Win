using System.IO;
using System.Text.Json;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Extensions;

namespace Rwml.Win.Launcher.Services;

internal sealed record ExtensionNote(string Name, string Description);

internal static class ExtensionNotes
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(LauncherSettings.DataRoot, "extension-notes.json");

    internal static string Key(string directory, ExtensionEntry entry) =>
        Path.TrimEndingDirectorySeparator(directory).ToUpperInvariant() + "|" +
        (entry.Id ?? "|" + entry.FileName.ToUpperInvariant());

    internal static Dictionary<string, ExtensionNote> Read()
    {
        try
        {
            using var stream = File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<Dictionary<string, ExtensionNote>>(stream) ?? [];
        }
        catch (FileNotFoundException)
        {
            return [];
        }
    }

    internal static Dictionary<string, ExtensionNote> Save(string key, ExtensionNote note)
    {
        lock (Gate)
        {
            var notes = Read();
            if (string.IsNullOrEmpty(note.Name) && string.IsNullOrEmpty(note.Description))
                notes.Remove(key);
            else
                notes[key] = note;

            var file = FilePath;
            var staged = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(staged, JsonSerializer.Serialize(notes));
                File.Move(staged, file, overwrite: true);
                return notes;
            }
            finally
            {
                File.Delete(staged);
            }
        }
    }
}
