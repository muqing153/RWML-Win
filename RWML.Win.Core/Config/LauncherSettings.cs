using Rwml.Win.Core.Properties;
using System.Security.Principal;
using System.Text.Json;

namespace Rwml.Win.Core.Config;

public sealed record GameProfile(string Name, string Directory, string? JavaHome = null, bool UseGlobalExtensions = false, bool IsRwx = false,
    string? CustomExtensionDirectory = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExtensionDirectoryOverride => !string.IsNullOrWhiteSpace(CustomExtensionDirectory)
        ? CustomExtensionDirectory : UseGlobalExtensions ? LauncherSettings.GlobalExtensionDirectory : null;
}

public enum LauncherTheme { System, Light, Dark }

public enum LauncherBackdrop { Auto, Mica, Acrylic, MicaAlt, Solid }

/// <summary>
/// Per-user launcher preferences, including a possible game directory override.
/// </summary>
public sealed class LauncherSettings
{
    private const string Key = "gameDirectory";
    private static readonly bool IsInstalled = File.Exists(Path.Combine(AppContext.BaseDirectory, "installed-layout.txt"));

    private static readonly Lazy<string> RuntimeDataRoot = new(ResolveDataRoot);

    public bool KeepLauncherOpen { get; set; }

    public LauncherTheme Theme { get; set; }

    public LauncherBackdrop Backdrop { get; set; }

    public string? GameDirectory { get; set; }

    public List<GameProfile> Games { get; private set; } = [];
    public string? GlobalJavaHome { get; set; }

    public static string DataRoot => RuntimeDataRoot.Value;
    public const string GlobalExtensionDirectoryKey = "Rwml.Win.GlobalExtensionDirectory";

    public static string GlobalExtensionDirectory =>
        AppContext.GetData(GlobalExtensionDirectoryKey) as string
        ?? Path.Combine(DataRoot, "extensions");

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

    public static string FilePath => Path.Combine(DataRoot, "launcher.properties");

    private static string LocalAppDataRoot
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root))
            {
                root = Path.GetTempPath();
            }

            return root;
        }
    }

    private static string UserDataRoot => Path.Combine(LocalAppDataRoot, "RWML-Win");

    private static string ResolveDataRoot()
    {
        if (!IsInstalled)
            return AppContext.BaseDirectory;

        var destination = AppContext.BaseDirectory;
        var migrated = Path.Combine(destination, ".legacy-data-imported");
        if (File.Exists(migrated)) return destination;

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is { } user)
            {
                var previousProfile = Path.Combine(destination, "data", user.Value);
                ImportLegacyData(previousProfile, destination);
            }

            ImportLegacyData(UserDataRoot, destination);
            using var marker = File.Open(migrated, FileMode.OpenOrCreate);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            // Keep the source intact and allow a subsequent launch to retry the import.
        }

        return destination;
    }

    private static void ImportLegacyData(string source, string destination)
    {
        foreach (var file in new[]
        {
            "launcher.properties", "extension-state.properties", "repository.properties", "language.txt",
            "rwml-win.log", "rwml-win.log.1", "launcher-error.log",
        })
            CopyLegacyFile(Path.Combine(source, file), Path.Combine(destination, file));

        foreach (var name in new[] { "extensions", "extensions-backup" })
        {
            var oldDirectory = Path.Combine(source, name);
            if (!Directory.Exists(oldDirectory)) continue;
            var newDirectory = Directory.CreateDirectory(Path.Combine(destination, name));
            foreach (var file in Directory.EnumerateFiles(oldDirectory))
                CopyLegacyFile(file, Path.Combine(newDirectory.FullName, Path.GetFileName(file)));
        }
    }

    private static void CopyLegacyFile(string source, string destination)
    {
        if (!File.Exists(source) || File.Exists(destination)) return;
        var staged = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(source, staged);
            // File.Copy preserves the read-only attribute on Windows.
            File.SetAttributes(staged, File.GetAttributes(staged) & ~FileAttributes.ReadOnly);
            File.Move(staged, destination);
        }
        catch (IOException) when (File.Exists(destination))
        {
            // A concurrent launcher already imported this file.
        }
        finally
        {
            File.Delete(staged);
        }
    }

    private static void MigrateLegacyFile()
    {
        try
        {
            if (File.Exists(FilePath)) return;
            var oldFile = IsInstalled
                ? Path.Combine(LocalAppDataRoot, "Programs", "RWML-Win", "launcher.properties")
                : Path.Combine(UserDataRoot, "launcher.properties");
            if (!File.Exists(oldFile)) return;
            Directory.CreateDirectory(DataRoot);
            CopyLegacyFile(oldFile, FilePath);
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
