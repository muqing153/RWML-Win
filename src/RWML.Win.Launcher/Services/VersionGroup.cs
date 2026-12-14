using Rwml.Win.Core.Versions;

namespace Rwml.Win.Launcher.Services;

public sealed class VersionChoice
{
    public required string Archive { get; init; }

    public required string Version { get; init; }

    public required string FileName { get; init; }

    public bool Selected { get; init; }

    public string Display => Version + "   " + FileName;
}

public sealed class VersionGroup
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required IReadOnlyList<VersionChoice> Choices { get; init; }

    public static IReadOnlyList<VersionGroup> FromArchives(IEnumerable<ExtensionArchiveInfo> archives,
        IReadOnlyDictionary<string, string> selectedVersions)
    {
        var groups = new List<VersionGroup>();
        foreach (var group in archives
                     .Where(item => item.Id is not null)
                     .GroupBy(item => item.Id!, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1))
        {
            var selected = selectedVersions.GetValueOrDefault(group.Key);
            var choices = group
                .OrderByDescending(item => ExtensionVersion.Parse(item.Version))
                .Select(item => new VersionChoice
                {
                    Archive = item.Archive,
                    Version = item.Version,
                    FileName = System.IO.Path.GetFileName(item.Archive),
                    Selected = selected is not null && selected == item.Identity,
                })
                .ToArray();
            groups.Add(new VersionGroup
            {
                Id = group.Key,
                Name = group.First().Name,
                Choices = choices,
            });
        }

        groups.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));
        return groups;
    }

    public static IReadOnlyList<ExtensionArchiveInfo> Scan(string directory)
    {
        var result = new List<ExtensionArchiveInfo>();
        if (!System.IO.Directory.Exists(directory))
        {
            return result;
        }

        foreach (var archive in System.IO.Directory.EnumerateFiles(directory, "*.jar")
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var descriptor = Rwml.Win.Core.Extensions.ExtensionDescriptorReader.Read(archive);
                result.Add(new ExtensionArchiveInfo
                {
                    Id = descriptor.Id,
                    Name = descriptor.Name,
                    Version = descriptor.Version,
                    Archive = archive,
                    Identity = Rwml.Win.Core.Extensions.ExtensionVersions.Identity(descriptor),
                });
            }
            catch (Rwml.Win.Core.Extensions.ExtensionException)
            {
                // Broken archives are listed by the extensions page, not by the version chooser.
            }
            catch (System.IO.IOException)
            {
            }
        }

        return result;
    }
}

public sealed class ExtensionArchiveInfo
{
    public string? Id { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }

    public required string Archive { get; init; }

    public required string Identity { get; init; }
}
