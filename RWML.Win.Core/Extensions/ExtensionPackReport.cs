// ============================================================
// 文件：RWML.Win.Core/Extensions/ExtensionPackReport.cs
// 职责：汇总一次 zip 扩展包导入的结果，包括成功导入、跳过与失败的条目信息。
// ============================================================
namespace Rwml.Win.Core.Extensions;

/// <summary>
/// 单个 zip 扩展包的导入结果。记录成功导入的条目、被跳过的成员和失败原因，供界面展示导入摘要。
/// 构造后所有集合均为副本且只读。
/// </summary>
public sealed class ExtensionPackReport
{
    /// <summary>创建导入报告。</summary>
    /// <param name="name">扩展包名称。</param>
    /// <param name="version">扩展包版本。</param>
    /// <param name="imported">成功导入的扩展条目集合。</param>
    /// <param name="skipped">被跳过成员的说明文本集合。</param>
    /// <param name="failed">失败成员路径到错误信息的映射。</param>
    public ExtensionPackReport(string name, string version, IEnumerable<ExtensionEntry> imported,
        IEnumerable<string> skipped, IDictionary<string, string> failed)
    {
        Name = name ?? string.Empty;
        Version = version ?? string.Empty;
        Imported = imported.ToArray();
        Skipped = skipped.ToArray();
        Failed = new Dictionary<string, string>(failed, StringComparer.Ordinal);
    }

    /// <summary>扩展包名称。</summary>
    public string Name { get; }

    /// <summary>扩展包版本。</summary>
    public string Version { get; }

    /// <summary>成功导入的扩展条目集合。</summary>
    public IReadOnlyList<ExtensionEntry> Imported { get; }

    /// <summary>被跳过成员的说明文本集合。</summary>
    public IReadOnlyList<string> Skipped { get; }

    /// <summary>失败成员路径到错误信息的映射。</summary>
    public IReadOnlyDictionary<string, string> Failed { get; }

    /// <summary>成功导入的扩展数量。</summary>
    public int Installed => Imported.Count;

    /// <summary>是否需要重启才能生效（有任意扩展导入即需要）。</summary>
    public bool RequiresRestart => Imported.Count > 0;
}
