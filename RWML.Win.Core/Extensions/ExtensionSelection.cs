// ============================================================
// 文件：RWML.Win.Core/Extensions/ExtensionSelection.cs
// 职责：计算一次加载计划，确定启用列表、框架界面、资源包、被排除项及不兼容原因。
// ============================================================
namespace Rwml.Win.Core.Extensions;

/// <summary>Load plan shared by the launcher, resource packs and dependency ordering.</summary>
public sealed class ExtensionSelection
{
    private ExtensionSelection(DependencyResolution resolution, IEnumerable<string> disabled,
        ExtensionDescriptor? framework, ExtensionDescriptor? resourcePack,
        IDictionary<string, string> resourcePackExcluded,
        IDictionary<string, string> incompatible)
    {
        Enabled = resolution.LoadOrder;
        Excluded = resolution.Excluded;
        Disabled = disabled.ToArray();
        Framework = framework;
        ResourcePack = resourcePack;
        ResourcePackExcluded = new Dictionary<string, string>(resourcePackExcluded, StringComparer.Ordinal);
        Incompatible = new Dictionary<string, string>(incompatible, StringComparer.Ordinal);
    }

    public IReadOnlyList<ExtensionDescriptor> Enabled { get; }

    public IReadOnlyList<string> Disabled { get; }

    public IReadOnlyDictionary<string, string> Excluded { get; }

    public IReadOnlyDictionary<string, string> Incompatible { get; }

    public ExtensionDescriptor? Framework { get; }

    public ExtensionDescriptor? ResourcePack { get; }

    public IReadOnlyDictionary<string, string> ResourcePackExcluded { get; }

    public static ExtensionSelection Resolve(IReadOnlyList<ExtensionDescriptor> descriptors,
        IEnumerable<string> disabledIds) =>
        Resolve(descriptors, disabledIds, null, null);

    public static ExtensionSelection Resolve(IReadOnlyList<ExtensionDescriptor> descriptors,
        IEnumerable<string> disabledIds, IReadOnlyDictionary<string, string>? selectedVersions,
        string? preferredResourcePack) =>
        Resolve(descriptors, disabledIds, selectedVersions, preferredResourcePack, new ExtensionDependencyResolver());

    internal static ExtensionSelection Resolve(IReadOnlyList<ExtensionDescriptor> descriptors,
        IEnumerable<string> disabledIds, IReadOnlyDictionary<string, string>? selectedVersions,
        string? preferredResourcePack, ExtensionDependencyResolver resolver)
    {
        var disabledSet = new HashSet<string>(disabledIds, StringComparer.Ordinal);
        var eligible = descriptors.Where(descriptor => !disabledSet.Contains(descriptor.Id)).ToList();
        var incompatible = new Dictionary<string, string>(StringComparer.Ordinal);
        var versions = ExtensionVersions.Resolve(eligible, selectedVersions, incompatible);
        var active = versions.LoadOrder.ToList();
        ExcludeIncompatibleDependents(active, incompatible);
        descriptors = active;

        var ordered = new List<ExtensionDescriptor>(resolver.Resolve(descriptors).LoadOrder);
        var seen = new HashSet<string>(ordered.Select(descriptor => descriptor.Id), StringComparer.Ordinal);
        foreach (var descriptor in descriptors)
        {
            if (seen.Add(descriptor.Id))
            {
                ordered.Add(descriptor);
            }
        }

        var candidates = new List<ExtensionDescriptor?>();
        foreach (var builtIn in new[] { false, true })
        {
            foreach (var descriptor in ordered)
            {
                if (IsFramework(descriptor) && descriptor.IsBuiltIn == builtIn
                    && !disabledSet.Contains(descriptor.Id))
                {
                    candidates.Add(descriptor);
                }
            }
        }

        candidates.Add(null); // No interface extension: load ordinary extensions only.

        foreach (var candidate in candidates)
        {
            var disabled = new HashSet<string>(StringComparer.Ordinal);
            var remaining = new List<ExtensionDescriptor>();
            foreach (var descriptor in descriptors)
            {
                if (disabledSet.Contains(descriptor.Id)
                    || (IsFramework(descriptor) && !ReferenceEquals(descriptor, candidate)))
                {
                    disabled.Add(descriptor.Id);
                }
                else
                {
                    remaining.Add(descriptor);
                }
            }

            var resolution = resolver.Resolve(remaining);
            if (candidate is not null && !resolution.LoadOrder.Contains(candidate))
            {
                continue;
            }

            foreach (var id in disabledSet)
            {
                disabled.Add(id);
            }

            var excluded = new Dictionary<string, string>(versions.Excluded, StringComparer.Ordinal);
            foreach (var pair in resolution.Excluded)
            {
                excluded[pair.Key] = pair.Value;
            }

            foreach (var pair in incompatible)
            {
                excluded[pair.Key] = pair.Value;
            }

            var pack = ChooseResourcePack(resolution.LoadOrder, preferredResourcePack);
            var packsSkipped = new Dictionary<string, string>(StringComparer.Ordinal);
            if (pack is not null)
            {
                var kept = new List<ExtensionDescriptor>();
                foreach (var descriptor in resolution.LoadOrder)
                {
                    if (descriptor.ResourcePack && descriptor.Id != pack.Id)
                    {
                        packsSkipped[descriptor.Id] = "resource pack '" + pack.Id + "' is active";
                        disabled.Add(descriptor.Id);
                    }
                    else
                    {
                        kept.Add(descriptor);
                    }
                }

                if (kept.Count != resolution.LoadOrder.Count)
                {
                    resolution = resolver.Resolve(kept);
                    foreach (var pair in resolution.Excluded)
                    {
                        excluded[pair.Key] = pair.Value;
                    }
                }
            }

            return new ExtensionSelection(new DependencyResolution(resolution.LoadOrder, excluded),
                disabled, candidate, pack, packsSkipped, incompatible);
        }

        throw new InvalidOperationException("The headless selection is always valid");
    }

    public static bool IsFramework(ExtensionDescriptor descriptor) =>
        !string.IsNullOrWhiteSpace(descriptor.UiFramework);

    /// <summary>The selected framework and its hard dependencies, for early UI staging.</summary>
    public IReadOnlyList<ExtensionDescriptor> InterfaceArchives()
    {
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (Framework is not null)
        {
            required.Add(Framework.Id);
        }

        bool changed;
        do
        {
            changed = false;
            foreach (var descriptor in Enabled)
            {
                if (required.Contains(descriptor.Id))
                {
                    foreach (var id in descriptor.DependencyIds())
                    {
                        changed |= required.Add(id);
                    }
                }
            }
        } while (changed);

        return Enabled
            .Where(descriptor => !descriptor.IsBuiltIn && required.Contains(descriptor.Id))
            .ToArray();
    }

    private static void ExcludeIncompatibleDependents(List<ExtensionDescriptor> descriptors,
        IDictionary<string, string> incompatible)
    {
        if (incompatible.Count == 0)
        {
            return;
        }

        bool removed;
        do
        {
            removed = false;
            for (var index = descriptors.Count - 1; index >= 0; index--)
            {
                var descriptor = descriptors[index];
                foreach (var dependency in descriptor.DependencyIds())
                {
                    if (incompatible.TryGetValue(dependency, out var problem))
                    {
                        incompatible[descriptor.Id] = "Required extension '" + dependency + "': " + problem;
                        descriptors.RemoveAt(index);
                        removed = true;
                        break;
                    }
                }
            }
        } while (removed);
    }

    private static ExtensionDescriptor? ChooseResourcePack(IReadOnlyList<ExtensionDescriptor> order,
        string? preferred)
    {
        ExtensionDescriptor? first = null;
        foreach (var descriptor in order)
        {
            if (!descriptor.ResourcePack)
            {
                continue;
            }

            if (preferred is not null && preferred == descriptor.Id)
            {
                return descriptor;
            }

            first ??= descriptor;
        }

        return first;
    }
}
