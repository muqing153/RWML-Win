using Rwml.Win.Core.Properties;
using System.Text.Json;

namespace Rwml.Win.Core.Config;

public sealed record GameProfile(string Name, string Directory, string? JavaHome = null, bool UseGlobalExtensions = false);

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

    public List<GameProfile> Games { get; private set; } = [];
    public string? GlobalJavaHome { get; set; }

    public static string DataRoot => Path.GetDirectoryName(FilePath)!;
    public const string GlobalExtensionDirectoryKey = "Rwml.Win.GlobalExtensionDirectory";

    public static string GlobalExtensionDirectory =>
        AppContext.GetData(GlobalExtensionDirectoryKey) as string
        ?? Path.Combine(AppContext.BaseDirectory, "extensions");

    public static bool SameDirectory(string? first, string? second) =>
        first is not null && second is not null && string.Equals(
            Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second),
            StringComparison.OrdinalIgnoreCase);

    public GameProfile? DefaultGame => Games.FirstOrDefault(game => SameDirectory(game.Directory, GameDirectory));

    public IEnumerable<GameProfile> OrderedGames()
    {
        var preferred = DefaultGame;
        return Games.OrderByDescending(game => game == preferred);
    }

    public GameProfile? FindGame(string directory) =>
        Games.FirstOrDefault(game => SameDirectory(game.Directory, directory));

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "launcher.properties");

    private static string LegacyFilePath
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root))
            {
                root = Path.GetTempPath();
            }

            return Path.Combine(root, "RWML-Win", "launcher.properties");
        }
    }

    private static void MigrateLegacyFile()
    {
        try
        {
            if (File.Exists(FilePath) || !File.Exists(LegacyFilePath))
            {
                return;
            }

            Directory.CreateDirectory(DataRoot);
            File.Copy(LegacyFilePath, FilePath);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // 迁移失败时使用全新配置，不阻断启动器。
        }
    }

    public static LauncherSettings Load()
    {
        var result = new LauncherSettings();
        MigrateLegacyFile();
        try
        {
            if (File.Exists(FilePath))
            {
                var values = JavaProperties.LoadFile(FilePath);
                result.GameDirectory = values.Get(Key);
                result.GlobalJavaHome = values.Get("globalJavaHome");
                result.KeepLauncherOpen = bool.TryParse(values.Get("keepLauncherOpen"), out var keep) && keep;
                if (Enum.TryParse<LauncherTheme>(values.Get("theme"), true, out var theme) && Enum.IsDefined(theme))
                    result.Theme = theme;
                if (Enum.TryParse<LauncherBackdrop>(values.Get("backdrop"), true, out var backdrop) && Enum.IsDefined(backdrop))
                    result.Backdrop = backdrop;
                if (values.Get("games") is { } games)
                    result.Games = JsonSerializer.Deserialize<List<GameProfile>>(games) ?? [];
            }
        }
        catch (Exception failure) when (failure is IOException or JsonException)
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

        values.Set("games", JsonSerializer.Serialize(Games));
        if (!string.IsNullOrWhiteSpace(GlobalJavaHome))
            values.Set("globalJavaHome", GlobalJavaHome);

        Directory.CreateDirectory(DataRoot);
        var staged = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            values.Save(staged, "RWML for Windows launcher preferences");
            File.Move(staged, FilePath, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
    }
}
