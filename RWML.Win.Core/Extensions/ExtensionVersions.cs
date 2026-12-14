// ============================================================
// 文件：RWML.Win.Core/Extensions/ExtensionVersions.cs
// 职责：在依赖排序之前为同一扩展 ID 选定唯一归档，处理显式用户选择、版本兼容性与冲突剔除。
// ============================================================
using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>
/// 在依赖排序之前为每个扩展 ID 选定唯一归档。显式用户选择优先；
/// 没有选择时，先取满足约束最多的候选，再取版本最高者。解析是只读的，不修改任何持久化状态。
/// </summary>
public static class ExtensionVersions
{
    /// <summary>冲突剔除循环的最少轮数，保证即使描述符很少也能收敛。</summary>
    private const int MinimumRounds = 4;

    /// <summary>
    /// 计算归档的身份标识：优先使用内容 SHA-256，缺失时退化为 <c>version:版本号</c> 文本。
    /// </summary>
    /// <param name="descriptor">目标扩展描述符。</param>
    /// <returns>用于持久化与比对的稳定身份字符串。</returns>
    public static string Identity(ExtensionDescriptor descriptor) =>
        string.IsNullOrEmpty(descriptor.SourceSha256) ? "version:" + descriptor.Version : descriptor.SourceSha256;

    /// <summary>
    /// 解析每个扩展 ID 的唯一版本并返回依赖排序结果；不收集不兼容详情。
    /// </summary>
    /// <param name="descriptors">全部候选描述符，可能包含同一 ID 的多个版本。</param>
    /// <param name="choices">用户显式选择的 ID 到身份标识映射，可为 null。</param>
    public static DependencyResolution Resolve(IReadOnlyList<ExtensionDescriptor> descriptors,
        IReadOnlyDictionary<string, string>? choices) =>
        Resolve(descriptors, choices, new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>
    /// 解析每个扩展 ID 的唯一版本，并把不兼容原因写入调用方提供的字典。
    /// </summary>
    /// <param name="descriptors">全部候选描述符。</param>
    /// <param name="choices">用户显式选择，可为 null。</param>
    /// <param name="incompatible">输出参数：ID 到不兼容原因的映射。</param>
    internal static DependencyResolution Resolve(IReadOnlyList<ExtensionDescriptor> descriptors,
        IReadOnlyDictionary<string, string>? choices, IDictionary<string, string> incompatible)
    {
        var selected = choices ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var candidates = Candidates(descriptors);

        var dropped = new HashSet<string>(StringComparer.Ordinal);
        var excluded = new Dictionary<string, string>(StringComparer.Ordinal);
        var compatible = new HashSet<ExtensionDescriptor>();

        // 已记录的选中项必须仍然存在。若某 ID 只剩一个候选，则忽略该选择，
// 以免替换归档后还要用户重新确认一次。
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

    /// <summary>当显式选择指向已不存在的归档时返回 true。</summary>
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

    /// <summary>
    /// 按 ID 对描述符分组，过滤掉被外部归档取代的内置项，并按身份去重。
    /// 返回顺序保持与输入一致，便于稳定选择。
    /// </summary>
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
                // 同 ID 已安装的外部归档会取代宿主类路径中的内置描述符。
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

    /// <summary>收集所有活跃扩展声明的依赖需求，按被依赖 ID 分组。</summary>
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

    /// <summary>
    /// 为每个未被剔除的 ID 选出唯一描述符：尊重显式选择，否则按需求满足度和版本高低选择。
    /// </summary>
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

    /// <summary>
    /// 选出最佳候选：先比满足的依赖需求数量，数量相同时取版本更高者。
    /// </summary>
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

    /// <summary>
    /// 检查挑选结果是否满足全部依赖约束，返回违规扩展 ID 及可读原因。
    /// </summary>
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

    /// <summary>按身份标识在候选集合中查找描述符，找不到时返回 null。</summary>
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
