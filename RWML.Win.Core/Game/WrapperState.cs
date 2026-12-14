// ============================================================
// 文件：RWML.Win.Core/Game/WrapperState.cs
// 职责：读写包装器专属元数据 rwml-win.json，记录启动器版本、被替换的游戏入口可执行文件与 Java 运行时来源，且不影响 RWML 自身状态文件。
// ============================================================
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rwml.Win.Core.Game;

/// <summary>
/// 包装器专属元数据（<c>rwml-win.json</c>）。RWML 自身的文件保持不动，
/// 以便 Java 宿主能在此包装器旁照常完成安装、检查与还原。
/// </summary>
public sealed class WrapperState
{
    /// <summary>包装器元数据文件的固定文件名。</summary>
    public const string FileName = "rwml-win.json";

    /// <summary>写入该元数据时的启动器版本号。</summary>
    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    /// <summary>写入时的 UTC 时间（ISO 8601 往返格式）。</summary>
    [JsonPropertyName("installedAt")]
    public string InstalledAt { get; init; } = string.Empty;

    /// <summary>被启动器替换的游戏可执行文件名（优先 64 位）。</summary>
    [JsonPropertyName("entryExecutable")]
    public string EntryExecutable { get; init; } = GameLocator.MaximumExecutable;

    /// <summary>被替换前的原始可执行文件备份名（<c>.rwml-original</c>）。</summary>
    [JsonPropertyName("originalExecutable")]
    public string OriginalExecutable { get; init; } = GameLocator.MaximumExecutableBackup;

    /// <summary>Java 运行时来源，取值为 <c>bundled</c> 或 <c>system</c>。</summary>
    [JsonPropertyName("javaRuntime")]
    public string JavaRuntime { get; init; } = "system";

    /// <summary>获取指定游戏目录下包装器元数据文件的完整路径。</summary>
    /// <param name="gameDirectory">游戏安装目录。</param>
    /// <returns>元数据文件路径。</returns>
    public static string PathFor(string gameDirectory) =>
        Path.Combine(gameDirectory, FileName);

    /// <summary>读取并反序列化包装器元数据；文件缺失或内容损坏时返回 <c>null</c>。</summary>
    /// <param name="gameDirectory">游戏安装目录。</param>
    /// <returns>解析成功的状态对象，否则为 <c>null</c>。</returns>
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

    /// <summary>将当前元数据以缩进的 UTF-8 JSON（无 BOM）写入游戏目录。</summary>
    /// <param name="gameDirectory">写入的目标游戏目录。</param>
    public void Write(string gameDirectory)
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
        File.WriteAllText(PathFor(gameDirectory), json + Environment.NewLine,
            new UTF8Encoding(false));
    }

    /// <summary>创建新的元数据对象，安装时间取当前 UTC 时刻，运行来源按是否随附设置。</summary>
    /// <param name="version">启动器版本号。</param>
    /// <param name="bundledRuntime">是否使用随附的 Java 运行时。</param>
    /// <returns>新的 <see cref="WrapperState"/> 实例。</returns>
    public static WrapperState Create(string version, bool bundledRuntime) => new()
    {
        Version = version,
        InstalledAt = DateTime.UtcNow.ToString("o"),
        JavaRuntime = bundledRuntime ? "bundled" : "system",
    };

    /// <summary>返回一份副本，仅改变 Java 运行时来源，保留原安装时间等其余字段。</summary>
    /// <param name="bundledRuntime">是否改为使用随附的 Java 运行时。</param>
    /// <returns>修改了运行时来源的新实例。</returns>
    public WrapperState WithJavaRuntime(bool bundledRuntime) => new()
    {
        Version = Version,
        InstalledAt = InstalledAt,
        EntryExecutable = EntryExecutable,
        OriginalExecutable = OriginalExecutable,
        JavaRuntime = bundledRuntime ? "bundled" : "system",
    };
}
