namespace Rwml.Win.Core.Extensions;

/// <summary>
/// Orders extensions by <c>dependsOn</c>, <c>loadAfter</c> and <c>loadBefore</c>.
/// Unresolvable dependencies and cycles are reported instead of thrown.
/// </summary>
public sealed class ExtensionDependencyResolver
{
    private readonly Func<string, string> _unresolvedDependency;
    private readonly Func<string> _selfDependency;

    public ExtensionDependencyResolver()
        : this(required => $"Unresolved dependency '{required}'",
            () => "Declares itself as its own dependency")
    {
    }

    public ExtensionDependencyResolver(Func<string, string> unresolvedDependency, Func<string> selfDependency)
    {
        _unresolvedDependency = unresolvedDependency;
        _selfDependency = selfDependency;
    }

    public DependencyResolution Resolve(IReadOnlyList<ExtensionDescriptor> descriptors)
    {
        var byId = new List<ExtensionDescriptor>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var descriptor in descriptors)
        {
            if (!index.ContainsKey(descriptor.Id))
            {
                index[descriptor.Id] = byId.Count;
                byId.Add(descriptor);
            }
            else
            {
                byId[index[descriptor.Id]] = descriptor;
            }
        }

        var excluded = new Dictionary<string, string>(StringComparer.Ordinal);

        // Step 1: recursively drop extensions with missing hard dependencies.
        bool changed;
        do
        {
            changed = false;
            foreach (var descriptor in byId)
            {
                if (excluded.ContainsKey(descriptor.Id))
                {
                    continue;
                }

                foreach (var required in descriptor.DependencyIds())
                {
                    if (!index.ContainsKey(required) || excluded.ContainsKey(required))
                    {
                        excluded[descriptor.Id] = _unresolvedDependency(required);
                        changed = true;
                        break;
                    }
                }
            }
        } while (changed);

        // Step 2: build ordering edges.
        var successors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var indegree = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var descriptor in byId)
        {
            if (excluded.ContainsKey(descriptor.Id))
            {
                continue;
            }

            successors[descriptor.Id] = new List<string>();
            indegree[descriptor.Id] = 0;
        }

        foreach (var descriptor in byId)
        {
            if (excluded.ContainsKey(descriptor.Id))
            {
                continue;
            }

            foreach (var predecessor in descriptor.DependencyIds())
            {
                AddEdge(predecessor, descriptor.Id, successors, excluded);
            }

            foreach (var predecessor in descriptor.LoadAfter)
            {
                AddEdge(predecessor, descriptor.Id, successors, excluded);
            }

            foreach (var successor in descriptor.LoadBefore)
            {
                AddEdge(descriptor.Id, successor, successors, excluded);
            }
        }

        // A self-loop may have excluded a node; drop it and stale edges.
        foreach (var id in successors.Keys.Where(excluded.ContainsKey).ToArray())
        {
            successors.Remove(id);
            indegree.Remove(id);
        }

        foreach (var targets in successors.Values)
        {
            targets.RemoveAll(target => !successors.ContainsKey(target));
        }

        foreach (var key in indegree.Keys.ToArray())
        {
            indegree[key] = 0;
        }

        foreach (var targets in successors.Values)
        {
            foreach (var target in targets)
            {
                indegree[target]++;
            }
        }

        // Step 3: Kahn's algorithm, preserving descriptor order among ready nodes.
        var ready = new Queue<string>();
        foreach (var pair in indegree)
        {
            if (pair.Value == 0)
            {
                ready.Enqueue(pair.Key);
            }
        }

        var ordered = new List<ExtensionDescriptor>(successors.Count);
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        while (ready.Count > 0)
        {
            var id = ready.Dequeue();
            if (!emitted.Add(id))
            {
                continue;
            }

            ordered.Add(byId[index[id]]);
            if (!successors.TryGetValue(id, out var targets))
            {
                continue;
            }

            foreach (var target in targets)
            {
                var remaining = --indegree[target];
                if (remaining == 0)
                {
                    ready.Enqueue(target);
                }
            }
        }

        // Step 4: anything not emitted is in or behind a cycle.
        if (emitted.Count < successors.Count)
        {
            foreach (var id in successors.Keys)
            {
                if (!emitted.Contains(id))
                {
                    excluded[id] = "Involved in or blocked by a dependency cycle";
                }
            }
        }

        return new DependencyResolution(ordered, excluded);
    }

    private void AddEdge(string? predecessor, string? successor,
        IDictionary<string, List<string>> successors, IDictionary<string, string> excluded)
    {
        if (predecessor is null || successor is null)
        {
            return;
        }

        if (predecessor == successor)
        {
            excluded.TryAdd(predecessor, _selfDependency());
            return;
        }

        if (!successors.TryGetValue(predecessor, out var targets) || !successors.ContainsKey(successor))
        {
            return;
        }

        if (!targets.Contains(successor))
        {
            targets.Add(successor);
        }
    }
}
