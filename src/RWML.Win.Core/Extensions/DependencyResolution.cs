namespace Rwml.Win.Core.Extensions;

/// <summary>Result of ordering a set of extensions by their declared relationships.</summary>
public sealed class DependencyResolution
{
    public DependencyResolution(IEnumerable<ExtensionDescriptor> loadOrder,
        IDictionary<string, string>? excluded = null)
    {
        LoadOrder = loadOrder.ToArray();
        Excluded = new Dictionary<string, string>(
            excluded ?? new Dictionary<string, string>(), StringComparer.Ordinal);
    }

    public IReadOnlyList<ExtensionDescriptor> LoadOrder { get; }

    public IReadOnlyDictionary<string, string> Excluded { get; }
}
