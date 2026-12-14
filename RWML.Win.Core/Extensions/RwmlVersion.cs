using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>Version compatibility for extensions that require a newer RWML host.</summary>
public static class RwmlVersion
{
    private static string? _engineVersion;

    /// <summary>
    /// The RWML engine version detected from the installed <c>game-lib.jar</c>. Extensions declare a
    /// minimum engine version, so compatibility is judged against the engine rather than this
    /// launcher's own software version. Falls back to the software version before a jar is read.
    /// </summary>
    public static string Current =>
        string.IsNullOrWhiteSpace(_engineVersion) ? AppInfo.SoftwareVersion : _engineVersion!;

    /// <summary>
    /// Records the engine version detected from the installed jar. An empty value clears it so
    /// <see cref="Current"/> falls back to the software version again.
    /// </summary>
    public static void UseEngineVersion(string? version) =>
        _engineVersion = string.IsNullOrWhiteSpace(version) ? null : version.Trim();

    public static string? Incompatibility(ExtensionDescriptor descriptor)
    {
        var minimum = descriptor.MinRwmlVersion;
        if (string.IsNullOrEmpty(minimum)
            || (Current != "unknown" && ExtensionVersion.Compare(Current, minimum) >= 0))
        {
            return null;
        }

        return "Incompatible with RWML " + Current + ". Upgrade to RWML " + minimum
            + " or later for this extension's required game mappings.";
    }
}
