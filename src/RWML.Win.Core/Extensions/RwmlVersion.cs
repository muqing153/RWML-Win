using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>Version compatibility for extensions that require a newer RWML host.</summary>
public static class RwmlVersion
{
    public static string Current { get; } = ReadVersion();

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

    private static string ReadVersion()
    {
        var version = typeof(RwmlVersion).Assembly.GetName().Version;
        return version is null ? "unknown" : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}
