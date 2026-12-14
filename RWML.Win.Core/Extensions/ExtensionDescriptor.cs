using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>
/// Immutable metadata of one extension, merged from <c>META-INF/extension.properties</c>
/// and information read from the archive itself.
/// </summary>
public sealed class ExtensionDescriptor
{
    public required string Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = "1.0.0";
    public string Description { get; init; } = string.Empty;
    public IReadOnlyList<string> Authors { get; init; } = Array.Empty<string>();
    public string License { get; init; } = string.Empty;
    public string LicenseUrl { get; init; } = string.Empty;
    public string Homepage { get; init; } = string.Empty;
    public string Icon { get; init; } = string.Empty;
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public string ApiVersion { get; init; } = "1.0";
    public int RequiredJavaVersion { get; init; } = 8;
    public string MainClass { get; init; } = string.Empty;
    public string UiFramework { get; init; } = string.Empty;
    public bool ResourcePack { get; init; }
    public IReadOnlyList<string> DependsOn { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> LoadBefore { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> LoadAfter { get; init; } = Array.Empty<string>();
    public string? Source { get; init; }
    public long SourceSize { get; init; }
    public string SourceSha256 { get; init; } = string.Empty;
    public string MinRwmlVersion { get; init; } = string.Empty;

    public bool IsBuiltIn => Source is null;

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

    public ExtensionDescriptor WithOptionalEntryPoint() => With(mainClass: string.Empty);

    public ExtensionDescriptor WithRequiredJavaVersion(int javaVersion) => With(requiredJavaVersion: javaVersion);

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

    public override string ToString() =>
        $"ExtensionDescriptor{{id='{Id}', name='{Name}', version='{Version}', java={RequiredJavaVersion}, " +
        $"dependsOn=[{string.Join(",", DependsOn)}], mainClass='{MainClass}', uiFramework='{UiFramework}'}}";
}
