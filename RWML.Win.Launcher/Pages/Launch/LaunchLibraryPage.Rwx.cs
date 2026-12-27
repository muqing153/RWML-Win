using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace Rwml.Win.Launcher.Pages.Launch;

public partial class LaunchLibraryPage
{
    private static string RwxExecutable(string directory) => Path.Combine(directory, "RWX.exe");

    internal static bool IsRwxDirectory(string directory) => File.Exists(RwxExecutable(directory));

    internal static string? ReadRwxVersion(string directory)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(RwxExecutable(directory)).ProductVersion;
        }
        catch (Exception failure) when (failure is IOException or Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<string> RwxCandidates()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady))
        {
            yield return Path.Combine(drive.RootDirectory.FullName, "Program Files", "RWX");
            yield return Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)", "RWX");
        }

        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "RWX");
    }
}
