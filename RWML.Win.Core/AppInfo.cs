namespace Rwml.Win.Core;

/// <summary>
/// Product-level metadata for the Windows launcher itself. The software version describes this
/// launcher/wrapper build and is deliberately independent from the RWML engine version, which is
/// detected dynamically from the installed <c>game-lib.jar</c> (see
/// <see cref="Rwml.Win.Core.Game.JarVersion"/>).
/// </summary>
public static class AppInfo
{
    /// <summary>
    /// Version of this launcher build, taken from the assembly version defined by
    /// <c>Directory.Build.props</c>.
    /// </summary>
    public static string SoftwareVersion { get; } = ReadSoftwareVersion();

    private static string ReadSoftwareVersion()
    {
        var version = typeof(AppInfo).Assembly.GetName().Version;
        return version is null ? "1.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}