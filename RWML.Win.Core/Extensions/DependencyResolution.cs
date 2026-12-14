// ============================================================
// 文件：RWML.Win.Core/Extensions/DependencyResolution.cs
// 职责：承载扩展依赖解析的结果，包含最终确定的加载顺序与被排除扩展及其原因。
// ============================================================
namespace Rwml.Win.Core.Extensions;

/// <summary>
/// 扩展依赖排序的结果，封装按声明关系排定的加载顺序，以及无法加载的扩展及其排除原因。
/// 该对象由 <see cref="ExtensionDependencyResolver"/> 一次性创建，创建后不可变。
/// </summary>
public sealed class DependencyResolution
{
    /// <summary>使用给定的加载顺序与排除表创建解析结果。</summary>
    /// <param name="loadOrder">按依赖关系排定后的扩展描述符序列。</param>
    /// <param name="excluded">被排除扩展的 ID 及排除原因键值对；为 <c>null</c> 时使用空表。</param>
    public DependencyResolution(IEnumerable<ExtensionDescriptor> loadOrder,
        IDictionary<string, string>? excluded = null)
    {
        LoadOrder = loadOrder.ToArray();
        Excluded = new Dictionary<string, string>(
            excluded ?? new Dictionary<string, string>(), StringComparer.Ordinal);
    }

    /// <summary>最终确定的扩展加载顺序；排序时依赖项总排在使用者之前。</summary>
    public IReadOnlyList<ExtensionDescriptor> LoadOrder { get; }

    /// <summary>被排除的扩展 ID 到排除原因的映射（如依赖缺失、循环依赖等）。</summary>
    public IReadOnlyDictionary<string, string> Excluded { get; }
}
