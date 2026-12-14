using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rwml.Win.Core.Game;

/// <summary>
/// Contents of <c>rwml-install.json</c>, written in the same shape as the original installer so
/// both hosts can inspect the installation.
/// </summary>
public sealed class InstallState
{
    public const string FileName = "rwml-install.json";

    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("installedAt")]
    public string InstalledAt { get; init; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = string.Empty;

    [JsonPropertyName("runtime")]
    public string Runtime { get; init; } = "system";

    [JsonPropertyName("originalBackup")]
    public bool OriginalBackup { get; init; }

    [JsonIgnore]
    public bool BundledRuntime => string.Equals(Runtime, "bundled", StringComparison.OrdinalIgnoreCase);

    public static string PathFor(string gameDirectory) =>
        System.IO.Path.Combine(gameDirectory, FileName);

    public static InstallState? Read(string gameDirectory)
    {
        var file = PathFor(gameDirectory);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<InstallState>(File.ReadAllText(file, Encoding.UTF8));
        }
        catch (Exception failure) when (failure is JsonException or IOException)
        {
            return null;
        }
    }

    public void Write(string gameDirectory)
    {
        Directory.CreateDirectory(gameDirectory);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
        File.WriteAllText(PathFor(gameDirectory), json + Environment.NewLine,
            new UTF8Encoding(false));
    }

    public static InstallState Create(string version, string sha256, bool bundledRuntime,
        bool originalBackup) => new()
    {
        Version = version,
        InstalledAt = DateTime.UtcNow.ToString("o"),
        Sha256 = sha256,
        Runtime = bundledRuntime ? "bundled" : "system",
        OriginalBackup = originalBackup,
    };
}
