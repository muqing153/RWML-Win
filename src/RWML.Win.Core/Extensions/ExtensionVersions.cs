using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>
/// Chooses one archive per extension ID before dependency ordering. Explicit user choices win;
/// otherwise the candidate satisfying the most constraints, then the highest version, wins.
/// </summary>
public static class ExtensionVersions
{
    private const int MinimumRounds = 4;

    public static string Identity(ExtensionDescriptor descriptor) =>
        string.IsNullOrEmpty(descriptor.SourceSha256) ? "version:" + descriptor.Version : descriptor.SourceSha256;

    public static DependencyResolution Resolve(IReadOnlyList<ExtensionDescriptor> descriptors,
        IReadOnlyDictionary<string, string>? choices) =>
        Resolve(descriptors, choices, new Dictionary<string, string>(StringComparer.Ordinal));

    internal static DependencyResolution Resolve(IReadOnlyList<ExtensionDescriptor> descriptors,
        IReadOnlyDictionary<string, string>? choices, IDictionary<string, string> incompatible)
    {
        var selected = choices ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var candidates = Candidates(descriptors);

        var dropped = new HashSet<string>(StringComparer.Ordinal);
        var excluded = new Dictionary<string, string>(StringComparer.Ordinal);
        var compatible = new HashSet<ExtensionDescriptor>();

        // A recorded choice must still exist. A single candidate ignores the choice because
        // replacing an archive should not force the user to confirm again.
        foreach (var group in candidates)
        {
            var id = group.Key;
            var installed = group.Value;
            selected.TryGetValue(id, out var choice);
            var pinned = choice is null ? null : Find(installed, choice);
            if (choice is not null && pinned is null && installed.Count > 1)
            {
                dropped.Add(id);
                excluded[id] = "The selected version of '" + id
                    + "' is no longer installed; choose another version";
                continue;
            }

            var supported = new List<ExtensionDescriptor>();
            foreach (var candidate in installed)
            {
                if (RwmlVersion.Incompatibility(candidate) is null)
                {
                    supported.Add(candidate);
                }
            }

            var problem = pinned is null ? null : RwmlVersion.Incompatibility(pinned);
            if (supported.Count == 0 && problem is null)
            {
                problem = RwmlVersion.Incompatibility(Best(installed, null)!);
            }

            if (problem is not null)
            {
                dropped.Add(id);
                excluded[id] = problem;
                incompatible[id] = problem;
                continue;
            }

            group.Value.Clear();
            group.Value.AddRange(supported);
            foreach (var descriptor in supported)
            {
                compatible.Add(descriptor);
            }
        }

        var picked = new Dictionary<string, ExtensionDescriptor>(StringComparer.Ordinal);
        var rounds = Math.Max(MinimumRounds, descriptors.Count + 1);
        for (var round = 0; round < rounds; round++)
        {
            var active = new List<ExtensionDescriptor>();
            foreach (var descriptor in descriptors)
            {
                if (!dropped.Contains(descriptor.Id) && compatible.Contains(descriptor))
                {
                    active.Add(descriptor);
                }
            }

            picked = Pick(candidates, Required(active), selected, dropped);
            var violations = Violations(active, picked);
            if (violations.Count == 0)
            {
                break;
            }

            foreach (var violation in violations)
            {
                dropped.Add(violation.Key);
                excluded.TryAdd(violation.Key, violation.Value);
            }
        }

        var chosen = new List<ExtensionDescriptor>();
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var descriptor in descriptors)
        {
            if (dropped.Contains(descriptor.Id))
            {
                continue;
            }

            if (picked.TryGetValue(descriptor.Id, out var winner) && emitted.Add(descriptor.Id))
            {
                chosen.Add(winner);
            }
        }

        return new DependencyResolution(chosen, excluded);
    }

    /// <summary>True when an explicit choice points at an archive that no longer exists.</summary>
    public static bool HasStaleSelection(IReadOnlyList<ExtensionDescriptor> descriptors,
        IReadOnlyDictionary<string, string>? choices)
    {
        if (choices is null || choices.Count == 0)
        {
            return false;
        }

        foreach (var group in Candidates(descriptors))
        {
            if (!choices.TryGetValue(group.Key, out var choice) || group.Value.Count == 1)
            {
                continue;
            }

            if (Find(group.Value, choice) is null)
            {
                return true;
            }
        }

        return false;
    }

    private static List<KeyValuePair<string, List<ExtensionDescriptor>>> Candidates(
        IReadOnlyList<ExtensionDescriptor> descriptors)
    {
        var groups = new List<KeyValuePair<string, List<ExtensionDescriptor>>>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var descriptor in descriptors)
        {
            if (!index.TryGetValue(descriptor.Id, out var position))
            {
                position = groups.Count;
                index[descriptor.Id] = position;
                groups.Add(new KeyValuePair<string, List<ExtensionDescriptor>>(descriptor.Id,
                    new List<ExtensionDescriptor>()));
            }

            groups[position].Value.Add(descriptor);
        }

        var result = new List<KeyValuePair<string, List<ExtensionDescriptor>>>();
        foreach (var group in groups)
        {
            var external = group.Value.Any(descriptor => !descriptor.IsBuiltIn);
            var values = new List<ExtensionDescriptor>();
            foreach (var descriptor in group.Value)
            {
                // An installed archive replaces the host class-path descriptor for the same ID.
                if (external && descriptor.IsBuiltIn)
                {
                    continue;
                }

                if (values.Any(existing => Identity(existing) == Identity(descriptor)))
                {
                    continue;
                }

                values.Add(descriptor);
            }

            if (values.Count > 0)
            {
                result.Add(new KeyValuePair<string, List<ExtensionDescriptor>>(group.Key, values));
            }
        }

        return result;
    }

    private static Dictionary<string, List<ExtensionRequirement>> Required(
        IReadOnlyList<ExtensionDescriptor> active)
    {
        var requirements = new Dictionary<string, List<ExtensionRequirement>>(StringComparer.Ordinal);
        foreach (var descriptor in active)
        {
            foreach (var requirement in descriptor.Requirements())
            {
                if (!requirements.TryGetValue(requirement.Id, out var group))
                {
                    group = new List<ExtensionRequirement>();
                    requirements[requirement.Id] = group;
                }

                group.Add(requirement);
            }
        }

        return requirements;
    }

    private static Dictionary<string, ExtensionDescriptor> Pick(
        IReadOnlyList<KeyValuePair<string, List<ExtensionDescriptor>>> candidates,
        IReadOnlyDictionary<string, List<ExtensionRequirement>> requirements,
        IReadOnlyDictionary<string, string> choices,
        HashSet<string> dropped)
    {
        var picked = new Dictionary<string, ExtensionDescriptor>(StringComparer.Ordinal);
        foreach (var group in candidates)
        {
            var id = group.Key;
            if (dropped.Contains(id))
            {
                continue;
            }

            if (choices.TryGetValue(id, out var choice))
            {
                var chosen = Find(group.Value, choice);
                if (chosen is not null)
                {
                    picked[id] = chosen;
                    continue;
                }

                if (group.Value.Count > 1)
                {
                    continue;
                }
            }

            requirements.TryGetValue(id, out var required);
            picked[id] = Best(group.Value, required)!;
        }

        return picked;
    }

    private static ExtensionDescriptor? Best(IReadOnlyList<ExtensionDescriptor> candidates,
        IReadOnlyList<ExtensionRequirement>? requirements)
    {
        ExtensionDescriptor? best = null;
        var bestScore = -1;
        foreach (var candidate in candidates)
        {
            var score = 0;
            if (requirements is not null)
            {
                foreach (var requirement in requirements)
                {
                    if (requirement.SatisfiedBy(candidate.Version))
                    {
                        score++;
                    }
                }
            }

            if (best is null || score > bestScore
                || (score == bestScore && ExtensionVersion.Compare(candidate.Version, best.Version) > 0))
            {
                best = candidate;
                bestScore = score;
            }
        }

        return best;
    }

    private static Dictionary<string, string> Violations(IReadOnlyList<ExtensionDescriptor> active,
        IReadOnlyDictionary<string, ExtensionDescriptor> picked)
    {
        var violations = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var descriptor in active)
        {
            foreach (var requirement in descriptor.Requirements())
            {
                if (!picked.TryGetValue(requirement.Id, out var provider)
                    || requirement.SatisfiedBy(provider.Version))
                {
                    continue;
                }

                violations[descriptor.Id] = "Requires " + requirement.Text() + ", but " + requirement.Id
                    + " " + provider.Version + " is the version that satisfies the most extensions";
                break;
            }
        }

        return violations;
    }

    private static ExtensionDescriptor? Find(IReadOnlyList<ExtensionDescriptor> candidates, string identity)
    {
        foreach (var candidate in candidates)
        {
            if (Identity(candidate) == identity)
            {
                return candidate;
            }
        }

        return null;
    }
}
