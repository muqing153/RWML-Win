using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Config;

public enum LauncherTheme { System, Light, Dark }

public enum LauncherBackdrop { Auto, Mica, Acrylic, MicaAlt, Solid }

/// <summary>
/// Per-user launcher preferences, including a possible game directory override.
/// </summary>
public sealed class LauncherSettings
{
    private const string Key = "gameDirectory";

    public bool KeepLauncherOpen { get; set; }

    public LauncherTheme Theme { get; set; }

    public LauncherBackdrop Backdrop { get; set; }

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
                if (Enum.TryParse<LauncherTheme>(values.Get("theme"), true, out var theme) && Enum.IsDefined(theme))
                    result.Theme = theme;
                if (Enum.TryParse<LauncherBackdrop>(values.Get("backdrop"), true, out var backdrop) && Enum.IsDefined(backdrop))
                    result.Backdrop = backdrop;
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
        values.Set("theme", Theme.ToString());
        values.Set("backdrop", Backdrop.ToString());
        if (!string.IsNullOrWhiteSpace(GameDirectory))
        {
            values.Set(Key, GameDirectory);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        values.Save(FilePath, "RWML for Windows launcher preferences");
    }
}
