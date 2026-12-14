// ============================================================
// 文件：RWML.Win.Core/Game/InstallState.cs
// 职责：读写安装状态文件 rwml-install.json，记录已安装的引擎版本、哈希、运行时来源与原始备份情况，供安装器与启动器共同检查安装状态。
// ============================================================
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rwml.Win.Core.Game;

/// <summary>
/// <c>rwml-install.json</c> 的内容模型，按原始安装器相同的结构写出，
/// 使 WPF 启动器与 Java 宿主两端都能检查安装状态。每次安装/修复时写入，
/// 用于判断当前已安装的引擎版本与完整性。
/// </summary>
public sealed class InstallState
{
    /// <summary>安装状态文件的固定文件名。</summary>
    public const string FileName = "rwml-install.json";

    /// <summary>已安装的 RWML 引擎版本号。</summary>
    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    /// <summary>安装完成时的 UTC 时间（ISO 8601 往返格式）。</summary>
    [JsonPropertyName("installedAt")]
    public string InstalledAt { get; init; } = string.Empty;

    /// <summary>安装后 <c>game-lib.jar</c> 的 SHA-256 摘要，用于完整性校验。</summary>
    [JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = string.Empty;

    /// <summary>Java 运行时来源，取值为 <c>bundled</c>（随安装包附带）或 <c>system</c>（使用系统已装 JDK）。</summary>
    [JsonPropertyName("runtime")]
    public string Runtime { get; init; } = "system";

    /// <summary>是否已备份原始 <c>game-lib.jar</c>（存在 <c>.original</c> 备份）。</summary>
    [JsonPropertyName("originalBackup")]
    public bool OriginalBackup { get; init; }

    /// <summary>指示运行时是否为随附（bundled）来源的便捷只读属性，不参与序列化。</summary>
    [JsonIgnore]
    public bool BundledRuntime => string.Equals(Runtime, "bundled", StringComparison.OrdinalIgnoreCase);

    /// <summary>获取指定游戏目录下安装状态文件的完整路径。</summary>
    /// <param name="gameDirectory">游戏安装目录。</param>
    /// <returns>状态文件路径。</returns>
    public static string PathFor(string gameDirectory) =>
        System.IO.Path.Combine(gameDirectory, FileName);

    /// <summary>
    /// 读取并反序列化安装状态；文件不存在或内容损坏（JSON/IO 异常）时返回 <c>null</c>。
    /// </summary>
    /// <param name="gameDirectory">游戏安装目录。</param>
    /// <returns>解析成功的状态对象，否则为 <c>null</c>。</returns>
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

    /// <summary>将当前状态以缩进的 UTF-8 JSON（无 BOM）写入游戏目录，必要时先创建目录。</summary>
    /// <param name="gameDirectory">写入的目标游戏目录。</param>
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

    /// <summary>根据安装结果构造新的状态对象，安装时间自动取当前 UTC 时刻。</summary>
    /// <param name="version">引擎版本。</param>
    /// <param name="sha256">已安装 jar 的 SHA-256 摘要。</param>
    /// <param name="bundledRuntime">是否使用随附的 Java 运行时。</param>
    /// <param name="originalBackup">是否已备份原始 jar。</param>
    /// <returns>新的 <see cref="InstallState"/> 实例。</returns>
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
