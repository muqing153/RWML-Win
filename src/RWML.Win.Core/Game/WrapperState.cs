using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rwml.Win.Core.Game;

/// <summary>
/// Wrapper-specific metadata (<c>rwml-win.json</c>). RWML's own files are left untouched so the
/// Java host can still be installed, inspected and restored next to this wrapper.
/// </summary>
public sealed class WrapperState
{
    public const string FileName = "rwml-win.json";

    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("installedAt")]
    public string InstalledAt { get; init; } = string.Empty;

    /// <summary>The game executable that was replaced by the launcher (the 64-bit one if present).</summary>
    [JsonPropertyName("entryExecutable")]
    public string EntryExecutable { get; init; } = GameLocator.MaximumExecutable;

    [JsonPropertyName("originalExecutable")]
    public string OriginalExecutable { get; init; } = GameLocator.MaximumExecutableBackup;

    [JsonPropertyName("javaRuntime")]
    public string JavaRuntime { get; init; } = "system";

    public static string PathFor(string gameDirectory) =>
        Path.Combine(gameDirectory, FileName);

    public static WrapperState? Read(string gameDirectory)
    {
        var file = PathFor(gameDirectory);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<WrapperState>(File.ReadAllText(file, Encoding.UTF8));
        }
        catch (Exception failure) when (failure is JsonException or IOException)
        {
            return null;
        }
    }

    public void Write(string gameDirectory)
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
        File.WriteAllText(PathFor(gameDirectory), json + Environment.NewLine,
            new UTF8Encoding(false));
    }

    public static WrapperState Create(string version, bool bundledRuntime) => new()
    {
        Version = version,
        InstalledAt = DateTime.UtcNow.ToString("o"),
        JavaRuntime = bundledRuntime ? "bundled" : "system",
    };

    /// <summary>Returns a copy with the Java runtime source changed, keeping the install time.</summary>
    public WrapperState WithJavaRuntime(bool bundledRuntime) => new()
    {
        Version = Version,
        InstalledAt = InstalledAt,
        EntryExecutable = EntryExecutable,
        OriginalExecutable = OriginalExecutable,
        JavaRuntime = bundledRuntime ? "bundled" : "system",
    };
}
