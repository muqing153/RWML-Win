using Rwml.Win.Core.Versions;

// ============================================================
// 文件：RWML.Win.Core/Extensions/ExtensionDescriptor.cs
// 职责：描述单个扩展的不可变元数据（标识、版本、作者、入口点、依赖关系与来源信息）。
// ============================================================
using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>
/// 单个扩展的不可变元数据，由 <c>META-INF/extension.properties</c> 及从归档文件自身读取的信息合并而成。
/// 创建后不再改变；派生调整通过 <c>With...</c> 方法返回新的实例。
/// </summary>
public sealed class ExtensionDescriptor
{
    /// <summary>扩展的唯一标识。</summary>
    public required string Id { get; init; }
    /// <summary>扩展显示名称。</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>扩展版本号。</summary>
    public string Version { get; init; } = "1.0.0";
    /// <summary>扩展描述文本。</summary>
    public string Description { get; init; } = string.Empty;
    /// <summary>作者列表。</summary>
    public IReadOnlyList<string> Authors { get; init; } = Array.Empty<string>();
    /// <summary>许可证名称。</summary>
    public string License { get; init; } = string.Empty;
    /// <summary>许可证链接地址。</summary>
    public string LicenseUrl { get; init; } = string.Empty;
    /// <summary>项目主页地址。</summary>
    public string Homepage { get; init; } = string.Empty;
    /// <summary>图标资源路径。</summary>
    public string Icon { get; init; } = string.Empty;
    /// <summary>标签列表。</summary>
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    /// <summary>扩展面向的 API 版本。</summary>
    public string ApiVersion { get; init; } = "1.0";
    /// <summary>扩展要求的最低 Java 版本。</summary>
    public int RequiredJavaVersion { get; init; } = 8;
    /// <summary>扩展主类全名（入口点）。</summary>
    public string MainClass { get; init; } = string.Empty;
    /// <summary>扩展使用的 UI 框架标识。</summary>
    public string UiFramework { get; init; } = string.Empty;
    /// <summary>是否为资源包扩展。</summary>
    public bool ResourcePack { get; init; }
    /// <summary>硬依赖声明列表（每项可带版本约束）。</summary>
    public IReadOnlyList<string> DependsOn { get; init; } = Array.Empty<string>();
    /// <summary>声明当前扩展应先于哪些扩展加载。</summary>
    public IReadOnlyList<string> LoadBefore { get; init; } = Array.Empty<string>();
    /// <summary>声明当前扩展应后于哪些扩展加载。</summary>
    public IReadOnlyList<string> LoadAfter { get; init; } = Array.Empty<string>();
    /// <summary>扩展来源（归档文件路径）；为 <c>null</c> 表示内置扩展。</summary>
    public string? Source { get; init; }
    /// <summary>来源文件大小（字节）。</summary>
    public long SourceSize { get; init; }
    /// <summary>来源文件的 SHA-256 摘要。</summary>
    public string SourceSha256 { get; init; } = string.Empty;
    /// <summary>扩展要求的最低 RWML 宿主版本。</summary>
    public string MinRwmlVersion { get; init; } = string.Empty;

    /// <summary>是否为内置扩展（无来源文件）。</summary>
    public bool IsBuiltIn => Source is null;

    /// <summary>解析并返回 <c>DependsOn</c> 中声明的依赖要求集合。</summary>
    /// <returns>成功解析为 <see cref="ExtensionRequirement"/> 的列表，无法解析的项被忽略。</returns>
    public IReadOnlyList<ExtensionRequirement> Requirements()
    {
        var result = new List<ExtensionRequirement>();
        foreach (var token in DependsOn)
        {
            var requirement = ExtensionRequirement.Parse(token);
            if (requirement is not null)
            {
                result.Add(requirement);
            }
        }

        return result;
    }

    /// <summary>返回去重后的依赖扩展 ID 列表（去掉版本约束部分）。</summary>
    /// <returns>按声明顺序去重的依赖 ID 集合。</returns>
    public IReadOnlyList<string> DependencyIds()
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var requirement in Requirements())
        {
            if (seen.Add(requirement.Id))
            {
                ids.Add(requirement.Id);
            }
        }

        return ids;
    }

    /// <summary>判断给定依赖项的实际版本是否满足本扩展对它的版本约束。</summary>
    /// <param name="dependencyId">依赖扩展的 ID。</param>
    /// <param name="version">实际提供的依赖版本。</param>
    /// <returns>若该依赖存在版本约束且实际版本不满足则返回 <c>false</c>，否则返回 <c>true</c>。</returns>
    public bool Accepts(string dependencyId, string version)
    {
        foreach (var requirement in Requirements())
        {
            if (requirement.Id == dependencyId && !requirement.SatisfiedBy(version))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>创建内置扩展描述符的工厂方法。</summary>
    /// <param name="id">扩展 ID。</param>
    /// <param name="name">扩展名称。</param>
    /// <param name="version">扩展版本。</param>
    /// <param name="description">扩展描述。</param>
    /// <param name="mainClass">主类全名。</param>
    /// <param name="uiFramework">UI 框架标识。</param>
    /// <returns>来源为 <c>null</c> 的内置扩展描述符。</returns>
    public static ExtensionDescriptor BuiltIn(string id, string name, string version, string description,
        string mainClass, string uiFramework) =>
        new()
        {
            Id = id,
            Name = name,
            Version = version,
            Description = description,
            Authors = Array.Empty<string>(),
            License = "Apache-2.0",
            ApiVersion = "1.0",
            RequiredJavaVersion = 8,
            MainClass = mainClass,
            UiFramework = uiFramework,
            DependsOn = Array.Empty<string>(),
            LoadBefore = Array.Empty<string>(),
            LoadAfter = Array.Empty<string>(),
            Source = null,
            SourceSize = 0,
            SourceSha256 = string.Empty,
        };

    /// <summary>返回清空入口点（主类）后的新描述符，用于入口点可选的扩展。</summary>
    public ExtensionDescriptor WithOptionalEntryPoint() => With(mainClass: string.Empty);

    /// <summary>返回覆盖最低 Java 版本后的新描述符。</summary>
    /// <param name="javaVersion">新的最低 Java 版本。</param>
    public ExtensionDescriptor WithRequiredJavaVersion(int javaVersion) => With(requiredJavaVersion: javaVersion);

    /// <summary>复制当前实例并可选替换主类或最低 Java 版本的辅助方法。</summary>
    /// <param name="mainClass">新的主类全名；为 <c>null</c> 时沿用原值。</param>
    /// <param name="requiredJavaVersion">新的最低 Java 版本；为 <c>null</c> 时沿用原值。</param>
    /// <returns>调整后的新描述符实例。</returns>
    private ExtensionDescriptor With(string? mainClass = null, int? requiredJavaVersion = null) =>
        new()
        {
            Id = Id,
            Name = Name,
            Version = Version,
            Description = Description,
            Authors = Authors,
            License = License,
            LicenseUrl = LicenseUrl,
            Homepage = Homepage,
            Icon = Icon,
            Tags = Tags,
            ApiVersion = ApiVersion,
            RequiredJavaVersion = requiredJavaVersion ?? RequiredJavaVersion,
            MainClass = mainClass ?? MainClass,
            UiFramework = UiFramework,
            ResourcePack = ResourcePack,
            DependsOn = DependsOn,
            LoadBefore = LoadBefore,
            LoadAfter = LoadAfter,
            Source = Source,
            SourceSize = SourceSize,
            SourceSha256 = SourceSha256,
            MinRwmlVersion = MinRwmlVersion,
        };

    /// <summary>返回用于诊断的字符串表示，包含 ID、名称、版本、Java 版本、依赖与入口点。</summary>
    public override string ToString() =>
        $"ExtensionDescriptor{{id='{Id}', name='{Name}', version='{Version}', java={RequiredJavaVersion}, " +
        $"dependsOn=[{string.Join(",", DependsOn)}], mainClass='{MainClass}', uiFramework='{UiFramework}'}}";
}
