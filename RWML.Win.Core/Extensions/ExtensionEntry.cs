// ============================================================
// 文件：RWML.Win.Core/Extensions/ExtensionEntry.cs
// 职责：表示单个扩展归档（含无法读取的归档）的不可变管理视图，供启动器展示游戏实际加载情况。
// ============================================================
namespace Rwml.Win.Core.Extensions;

/// <summary>
/// 单个扩展归档的不可变管理数据，也覆盖无法读取的归档。
/// 对应 RWML 的 <c>ExtensionEntry</c>，使启动器能够准确呈示游戏将要加载的内容。
/// 构造后所有属性只读。
/// </summary>
public sealed class ExtensionEntry
{
    /// <summary>创建一个扩展条目。所有集合参数都会被复制为数组以保持不可变。</summary>
    /// <param name="id">扩展 ID；无法解析时为 <c>null</c>。</param>
    /// <param name="name">扩展名称。</param>
    /// <param name="version">扩展版本。</param>
    /// <param name="description">扩展描述。</param>
    /// <param name="authors">作者列表。</param>
    /// <param name="dependencies">依赖 ID 列表。</param>
    /// <param name="source">来源文件路径；内置扩展为 <c>null</c>。</param>
    /// <param name="builtIn">是否为内置扩展。</param>
    /// <param name="enabled">是否已启用。</param>
    /// <param name="loaded">是否已加载。</param>
    /// <param name="problem">加载或校验过程中发现的问题描述；无问题为空串。</param>
    /// <param name="versionSelected">是否已选定该版本。</param>
    /// <param name="versionChoiceRequired">是否需要用户在该扩展的多个版本中做出选择。</param>
    public ExtensionEntry(string? id, string name, string version, string description,
        IReadOnlyList<string> authors, IReadOnlyList<string> dependencies, string? source,
        bool builtIn, bool enabled, bool loaded, string problem,
        bool versionSelected = true, bool versionChoiceRequired = false)
    {
        Id = id;
        Name = name;
        Version = version;
        Description = description;
        Authors = authors.ToArray();
        Dependencies = dependencies.ToArray();
        Source = source;
        BuiltIn = builtIn;
        Enabled = enabled;
        Loaded = loaded;
        Problem = problem;
        VersionSelected = versionSelected;
        VersionChoiceRequired = versionChoiceRequired;
    }

    /// <summary>扩展 ID；无法读取的归档为 <c>null</c>。</summary>
    public string? Id { get; }

    /// <summary>扩展显示名称。</summary>
    public string Name { get; }

    /// <summary>扩展版本。</summary>
    public string Version { get; }

    /// <summary>扩展描述文本。</summary>
    public string Description { get; }

    /// <summary>作者列表。</summary>
    public IReadOnlyList<string> Authors { get; }

    /// <summary>依赖扩展 ID 列表。</summary>
    public IReadOnlyList<string> Dependencies { get; }

    /// <summary>来源文件路径；内置扩展为 <c>null</c>。</summary>
    public string? Source { get; }

    /// <summary>是否为内置扩展。</summary>
    public bool BuiltIn { get; }

    /// <summary>是否已启用。</summary>
    public bool Enabled { get; }

    /// <summary>是否已加载。</summary>
    public bool Loaded { get; }

    /// <summary>加载或校验过程中发现的问题；无问题为空串。</summary>
    public string Problem { get; }

    /// <summary>是否已选定该版本。</summary>
    public bool VersionSelected { get; }

    /// <summary>是否需要用户在该扩展的多个版本间做出选择。</summary>
    public bool VersionChoiceRequired { get; }

    /// <summary>条目是否有效（能否解析出扩展 ID）。</summary>
    public bool Valid => Id is not null;

    /// <summary>来源文件的文件名；内置扩展返回空串。</summary>
    public string FileName => Source is null ? string.Empty : Path.GetFileName(Source);

    /// <summary>返回“ID 或文件名 + 版本”的简短字符串表示。</summary>
    public override string ToString() => $"{Id ?? FileName} {Version}";
}
