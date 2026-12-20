using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Localization;

namespace Rwml.Win.Launcher.Pages.Launch;

public partial class LaunchLibraryPage
{
    private readonly HashSet<string> _runningRwx = new(StringComparer.OrdinalIgnoreCase);
    internal bool IsRwxRunning(string directory) => _runningRwx.Contains(directory);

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

    internal async Task StartRwxAsync(string directory)
    {
        if (!_runningRwx.Add(directory)) return;
        UpdateStartAvailability();
        try
        {
            if (!IsRwxDirectory(directory)) throw new FileNotFoundException(Strings.RwxMissingExecutable);
            using var process = Process.Start(new ProcessStartInfo(RwxExecutable(directory))
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException(Strings.LaunchFailed);
            await process.WaitForExitAsync();
        }
        catch (Exception failure) when (failure is IOException or Win32Exception or InvalidOperationException)
        {
            FluentDialogs.ShowInfo(_window, Strings.LaunchFailed, failure.Message, Strings.CommonClose);
        }
        finally
        {
            _runningRwx.Remove(directory);
            UpdateStartAvailability();
        }
    }
}
