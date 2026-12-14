using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rwml.Win.Core.Launch;

/// <summary>
/// Handoff file written by the WPF launcher and executed by the Steam shim. Keeping the plan on
/// disk lets the launcher window close completely before the game starts, while the shim keeps
/// the Steam session, overlay and playtime alive.
/// </summary>
public sealed class LaunchPlan
{
    [JsonPropertyName("executable")]
    public string Executable { get; init; } = string.Empty;

    [JsonPropertyName("workingDirectory")]
    public string WorkingDirectory { get; init; } = string.Empty;

    [JsonPropertyName("arguments")]
    public string[] Arguments { get; init; } = Array.Empty<string>();

    public static string NewPath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rwml-launch");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "launch-" + Guid.NewGuid().ToString("N") + ".json");
    }

    public void Write(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, json, new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    public static LaunchPlan? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var plan = JsonSerializer.Deserialize<LaunchPlan>(File.ReadAllText(path, Encoding.UTF8));
            return plan is null
                   || string.IsNullOrWhiteSpace(plan.Executable)
                   || string.IsNullOrWhiteSpace(plan.WorkingDirectory)
                ? null
                : plan;
        }
        catch (Exception failure) when (failure is IOException or JsonException)
        {
            return null;
        }
    }
}
