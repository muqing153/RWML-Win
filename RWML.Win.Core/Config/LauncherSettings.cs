using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Config;

/// <summary>
/// Per-user launcher preferences. The game directory normally comes from the wrapper location;
/// this file only remembers a manual override when the user picks another folder.
/// </summary>
public sealed class LauncherSettings
{
    private const string Key = "gameDirectory";

    public bool KeepLauncherOpen { get; set; }

    public string? GameDirectory { get; set; }

    public static string FilePath
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root))
            {
                root = Path.Combine(Path.GetTempPath(), "RWML-Win");
            }

            return Path.Combine(root, "RWML-Win", "launcher.properties");
        }
    }

    public static LauncherSettings Load()
    {
        var result = new LauncherSettings();
        try
        {
            if (File.Exists(FilePath))
            {
                var values = JavaProperties.LoadFile(FilePath);
                result.GameDirectory = values.Get(Key);
                result.KeepLauncherOpen = bool.TryParse(values.Get("keepLauncherOpen"), out var keep) && keep;
            }
        }
        catch (IOException)
        {
            // A malformed preferences file must not stop the launcher.
        }

        return result;
    }

    public void Save()
    {
        var values = new JavaProperties();
        values.Set("keepLauncherOpen", KeepLauncherOpen ? "true" : "false");
        if (!string.IsNullOrWhiteSpace(GameDirectory))
        {
            values.Set(Key, GameDirectory);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        values.Save(FilePath, "RWML for Windows launcher preferences");
    }
}
