// ============================================================
// 文件：RWML.Win.Core/Launch/LaunchPlan.cs
// 职责：定义启动计划的磁盘交接格式，负责计划的生成、原子写入与读取。
// ============================================================
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rwml.Win.Core.Launch;

/// <summary>
/// 由 WPF 启动器写出、再由 Steam shim 执行的交接文件。把启动计划落盘后，启动器窗口
/// 可以在游戏开始前完全关闭，而 shim 继续维持 Steam 会话、叠加层与游戏时长统计。
/// </summary>
public sealed class LaunchPlan
{
    /// <summary>要启动的可执行文件路径（通常是 java.exe）。</summary>
    [JsonPropertyName("executable")]
    public string Executable { get; init; } = string.Empty;

    /// <summary>进程的工作目录，一般为游戏安装目录。</summary>
    [JsonPropertyName("workingDirectory")]
    public string WorkingDirectory { get; init; } = string.Empty;

    /// <summary>传递给可执行文件的完整参数列表。</summary>
    [JsonPropertyName("arguments")]
    public string[] Arguments { get; init; } = Array.Empty<string>();

    [JsonPropertyName("expectsRwmlStaging")]
    public bool ExpectsRwmlStaging { get; init; } = true;

    /// <summary>在临时目录下生成一个唯一的启动计划文件路径。</summary>
    /// <returns>尚不存在的 JSON 文件路径。</returns>
    public static string NewPath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rwml-launch");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "launch-" + Guid.NewGuid().ToString("N") + ".json");
    }

    /// <summary>以缩进 JSON 形式把启动计划写入指定路径。</summary>
    /// <param name="path">目标文件路径。</param>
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
        // 先写临时文件再整体替换，避免读取方读到只写了一半的 JSON。
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, json, new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>读取并校验启动计划；文件缺失或内容无效时返回 <c>null</c>。</summary>
    /// <param name="path">启动计划文件路径。</param>
    /// <returns>有效的启动计划，或 <c>null</c>。</returns>
    public static LaunchPlan? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var plan = JsonSerializer.Deserialize<LaunchPlan>(File.ReadAllText(path, Encoding.UTF8));
            // 缺少可执行文件或工作目录的计划视为无效，交由调用方回退到其他启动路径。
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
