using System.Reflection;

namespace Rwml.Win.Core;

/// <summary>
/// Product-level metadata for the Windows launcher itself. The software version comes from the
/// shared build version and is independent from the RWML engine version detected from the
/// installed <c>game-lib.jar</c>.
/// </summary>
public static class AppInfo
{
    /// <summary>
    /// Version of this launcher build, taken from the informational assembly version generated
    /// from <c>Directory.Build.props</c>.
    /// </summary>
    public static string SoftwareVersion { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("The shared software version is missing from assembly metadata.");
}