using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Rwml.Win.Core.Config;
using Rwml.Win.Launcher.Localization;

namespace Rwml.Win.Launcher.Services;

internal static class GlobalExtensionInstall
{
    internal const string Argument = "--rwml-install-global-extension";
    internal const string ArchiveArgument = "--rwml-manage-global-archive";

    internal static bool CanWrite()
    {
        try
        {
            var directory = LauncherSettings.GlobalExtensionDirectory;
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static Task RunElevatedAsync(Uri index, string id, string previewVersion) =>
        RunElevatedAsync([Argument, index.AbsoluteUri, id, previewVersion]);

    internal static bool LooksLikeArchiveConflict(string message) =>
        message.Contains("already exists", StringComparison.OrdinalIgnoreCase)
        || message.Contains("newer version", StringComparison.OrdinalIgnoreCase)
        || message.Contains("occupied", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Replace", StringComparison.OrdinalIgnoreCase);

    internal static Task RunArchiveElevatedAsync(string action, string archive) =>
        RunElevatedAsync([ArchiveArgument, action, archive]);

    private static async Task RunElevatedAsync(string[] arguments)
    {
        var executable = Environment.ProcessPath
            ?? Path.Combine(AppContext.BaseDirectory, "RWML.Launcher.exe");
        var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(App).Assembly.Location);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(start) ?? throw new IOException(Strings.GlobalPluginInstallFailed);
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new IOException(Strings.GlobalPluginInstallFailed);
        }
        catch (Win32Exception failure) when (failure.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException(Strings.GlobalPluginInstallCancelled, failure);
        }
    }

    internal static bool ManageArchive(string action, string archive)
    {
        var directory = LauncherSettings.GlobalExtensionDirectory;
        var library = LauncherSession.CreateLibrary(directory, LauncherSettings.DataRoot);
        if (action == "remove")
        {
            if (!string.Equals(archive, Path.GetFileName(archive), StringComparison.Ordinal)
                || !archive.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Strings.GlobalPluginInstallFailed);

            library.RemoveArchive(Path.Combine(directory, archive));
            return true;
        }

        if (action is not ("import" or "replace") || !LauncherSession.IsExtensionArchive(archive))
            throw new IOException(Strings.GlobalPluginInstallFailed);

        using var stream = File.OpenRead(archive);
        if (archive.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            return library.TryImportArchive(stream, action == "replace").Conflict is null;
        }

        var report = library.ImportPack(stream, action == "replace");
        if (action == "import" && report.Failed.Values.Any(LooksLikeArchiveConflict))
            return false;
        if (report.Failed.Count > 0)
            throw new IOException(string.Join(Environment.NewLine, report.Failed.Values));
        return true;
    }

    internal static async Task InstallAsync(Uri index, string id, string version)
    {
        var temp = Directory.CreateTempSubdirectory("rwml-extensions-");
        try
        {
            using var repository = LauncherSession.OpenInstallRepository(index, null, temp.FullName);
            var report = version.Length == 0
                ? await repository.InstallAsync(id)
                : await repository.InstallPreviewAsync(id, version);
            var failures = report.Failed.Values.Concat(report.Skipped).ToArray();
            if (failures.Length > 0) throw new IOException(string.Join(Environment.NewLine, failures));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
