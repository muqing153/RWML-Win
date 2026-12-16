using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;

namespace Rwml.Win.Core.Game;

public static partial class JavaRuntime
{
    private static string SystemInstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "Eclipse Adoptium", "RWML Java " + RequiredFeatureVersion);

    public static void RefreshDetection() => VersionCache.Clear();

    private static string? ManagedSystemHome(int required)
    {
        var configured = Environment.GetEnvironmentVariable("JAVA_HOME", EnvironmentVariableTarget.Machine);
        return string.Equals(configured, SystemInstallDirectory, StringComparison.OrdinalIgnoreCase)
            && VersionOf(configured) >= required ? configured : null;
    }

    // Called only by the elevated runtime installation process.
    public static async Task InstallSystemAsync()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new UnauthorizedAccessException("Administrator approval is required to install Java for all users.");
        }

        var arch = ArchitectureName();
        var document = await GetStringAsync(string.Format(AssetsApi, RequiredFeatureVersion, "windows", arch),
            CancellationToken.None).ConfigureAwait(false);
        var installer = Package(document, "installer");
        if (installer is not { Checksum: { Length: 64 } checksum, Link: { } link }
            || !Uri.TryCreate(link, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.AbsolutePath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Adoptium did not provide a verified Java MSI for " + arch + ".");
        }

        var directory = Directory.CreateTempSubdirectory("rwml-java-");
        var msi = Path.Combine(directory.FullName, "temurin.msi");
        var home = SystemInstallDirectory;
        try
        {
            await DownloadAsync(link, msi, checksum, installer.Size, null, CancellationToken.None)
                .ConfigureAwait(false);

            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
            {
                UseShellExecute = false,
                WorkingDirectory = Environment.SystemDirectory
            };
            foreach (var argument in new[] { "/i", msi, "/passive", "/norestart", "ALLUSERS=1",
                         "ADDLOCAL=FeatureMain,FeatureEnvironment,FeatureJavaHome", "INSTALLDIR=" + home })
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start) ?? throw new IOException("Could not start Windows Installer.");
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (process.ExitCode is not (0 or 3010))
            {
                throw new IOException("Java installation failed. Windows Installer exit code: " + process.ExitCode);
            }

            if (JavaExecutable(home) is null)
            {
                throw new IOException("Java was not found in " + home + " after installation.");
            }

            // The MSI adds Java to PATH. Put it first so older Java entries remain usable by
            // absolute path without taking precedence over the newly selected default.
            using var environment = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", writable: true)
                ?? throw new IOException("Could not open the system environment.");
            var previous = environment.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            environment.SetValue("Path", PreferJavaOnPath(previous, home), RegistryValueKind.ExpandString);
            Environment.SetEnvironmentVariable("JAVA_HOME", home, EnvironmentVariableTarget.Machine);
        }
        finally
        {
            TryDeleteDirectory(directory.FullName);
        }
    }

    public static string? ActivateSystemJava()
    {
        RefreshDetection();
        var home = ManagedSystemHome(RequiredFeatureVersion);
        if (home is null) return null;

        var userHome = Environment.GetEnvironmentVariable("JAVA_HOME", EnvironmentVariableTarget.User);
        if (!string.IsNullOrWhiteSpace(userHome) && VersionOf(userHome) < RequiredFeatureVersion)
        {
            Environment.SetEnvironmentVariable("JAVA_HOME", home, EnvironmentVariableTarget.User);
        }

        Environment.SetEnvironmentVariable("JAVA_HOME", home);
        Environment.SetEnvironmentVariable("PATH", PreferJavaOnPath(Environment.GetEnvironmentVariable("PATH"), home));
        return home;
    }

    private static string PreferJavaOnPath(string? path, string home)
    {
        var bin = Path.Combine(home, "bin");
        var remaining = (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(entry => !string.Equals(entry.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar), bin,
                StringComparison.OrdinalIgnoreCase));
        return string.Join(Path.PathSeparator, remaining.Prepend(bin));
    }
}
