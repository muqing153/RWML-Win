using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using Microsoft.Win32;

namespace Rwml.Win.Installer.Services;

/// <summary>安装进度报告。</summary>
/// <param name="Percent">0-100。</param>
/// <param name="Task">当前任务描述。</param>
/// <param name="Detail">可选的文件级明细。</param>
internal sealed record InstallProgress(int Percent, string Task, string? Detail);

internal sealed class InstallException(string message) : Exception(message);

/// <summary>安装目标选项。</summary>
internal sealed record InstallOptions(
    string TargetDirectory,
    bool CreateDesktopShortcut,
    bool CreateStartMenuShortcut);

internal static class InstallService
{
    public const string PayloadResourceName = "Rwml.Win.Installer.Payload";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RWML-Win";
    private const string AppDisplayName = "RWML-Win";
    private const string Publisher = "RWPP Team";
    private const string LauncherExeName = "RWML.Launcher.exe";
    private const string SetupExeName = "RWML-Setup.exe";
    private const string ShortcutName = "RWML-Win.lnk";
    private const string StartMenuFolderName = "RWML-Win";
    private const string DefaultInstallDirectory = @"C:\Program Files\RWML-Win";

    public static string Version =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public static string? GetRegisteredInstallLocation()
    {
        using var key = Registry.LocalMachine.OpenSubKey(UninstallKey);
        return key?.GetValue("InstallLocation") as string;
    }

    public static bool IsInstalled()
    {
        var directory = GetRegisteredInstallLocation();
        return !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory);
    }

    public static string? GetInstalledVersion()
    {
        using var key = Registry.LocalMachine.OpenSubKey(UninstallKey);
        return key?.GetValue("DisplayVersion") as string;
    }

    public static bool DesktopShortcutExists() =>
        File.Exists(Path.Combine(GetCommonDesktopDirectory(), ShortcutName));

    public static bool StartMenuShortcutExists() =>
        File.Exists(Path.Combine(GetStartMenuDirectory(), ShortcutName));

    public static string GetDefaultInstallDirectory() =>
        GetRegisteredInstallLocation() is { Length: > 0 } registered
            ? registered
            : DefaultInstallDirectory;


    public static long GetPayloadSize()
    {
        using var stream = GetPayloadStream();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        return archive.Entries.Sum(entry => entry.Length);
    }

    public static bool IsLauncherRunning() =>
        Process.GetProcessesByName(Path.GetFileNameWithoutExtension(LauncherExeName)).Length > 0;

    public static async Task InstallAsync(
        InstallOptions options,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        if (IsLauncherRunning())
            throw new InstallException("RWML-Win 正在运行，请先关闭启动器后重试。");

        var target = EnsureTrailingSeparator(Path.GetFullPath(options.TargetDirectory));
        progress.Report(new InstallProgress(0, "正在准备", null));
        Directory.CreateDirectory(target);

        await ExtractPayloadAsync(target, progress, cancellationToken);

        // 复制安装器自身到安装目录，作为卸载程序。
        var self = Environment.ProcessPath;
        var setupCopy = Path.Combine(target, SetupExeName);
        if (self is not null &&
            !string.Equals(Path.GetFullPath(self), setupCopy, StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(self, setupCopy, true);
        }

        progress.Report(new InstallProgress(92, "正在创建快捷方式", null));
        if (options.CreateDesktopShortcut)
            CreateShortcut(GetCommonDesktopDirectory(), target);
        if (options.CreateStartMenuShortcut)
            CreateShortcut(GetStartMenuDirectory(), target);

        progress.Report(new InstallProgress(96, "正在写入注册表", null));
        RegisterUninstall(target);

        progress.Report(new InstallProgress(100, "安装完成", null));
    }

    public static async Task UninstallAsync(
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        var directory = GetRegisteredInstallLocation();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            throw new InstallException("未找到 RWML-Win 的安装记录。");

        var target = NormalizeDirectoryPath(directory);
        progress.Report(new InstallProgress(10, "正在删除快捷方式", null));
        TryDeleteFile(Path.Combine(GetCommonDesktopDirectory(), ShortcutName));
        TryDeleteFile(Path.Combine(GetStartMenuDirectory(), ShortcutName));
        TryDeleteDirectory(GetStartMenuDirectory());

        progress.Report(new InstallProgress(40, "正在删除注册表项", null));
        Registry.LocalMachine.DeleteSubKey(UninstallKey, throwOnMissingSubKey: false);

        progress.Report(new InstallProgress(70, "正在删除文件", null));
        var self = Environment.ProcessPath;
        var selfDirectory = self is null ? null : NormalizeDirectoryPath(self);
        if (selfDirectory is not null &&
            string.Equals(Path.GetDirectoryName(selfDirectory), target, StringComparison.OrdinalIgnoreCase))
        {
            // 卸载程序自身位于安装目录内，延迟删除以避开文件占用。
            Process.Start("cmd.exe",
                $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{target}\"");
        }
        else
        {
            await Task.Run(() => Directory.Delete(target + Path.DirectorySeparatorChar, recursive: true), cancellationToken);
        }

        progress.Report(new InstallProgress(100, "卸载完成", null));
    }

    private static async Task ExtractPayloadAsync(
        string target,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        using var stream = GetPayloadStream();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var total = archive.Entries.Sum(entry => entry.Length);
        if (total <= 0) total = 1;
        long done = 0;

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name)) continue; // 目录项

            var destination = Path.GetFullPath(Path.Combine(target, entry.FullName));
            if (!destination.StartsWith(target, StringComparison.OrdinalIgnoreCase))
                throw new InstallException("安装载荷包含非法路径。");

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var source = entry.Open();
            await using var file = new FileStream(
                destination, FileMode.Create, FileAccess.Write, FileShare.None);
            await source.CopyToAsync(file, cancellationToken);

            done += entry.Length;
            progress.Report(new InstallProgress(
                (int)(88L * done / total), "正在复制文件", entry.FullName));
        }
    }

    private static Stream GetPayloadStream() =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName)
        ?? throw new InstallException("安装载荷缺失，请重新获取安装程序。");

    private static void CreateShortcut(string directory, string targetDirectory)
    {
        Directory.CreateDirectory(directory);
        var target = Path.Combine(targetDirectory, LauncherExeName);

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InstallException("无法创建快捷方式：缺少 Windows Script Host。");
        dynamic shell = Activator.CreateInstance(shellType)!;
        var link = shell.CreateShortcut(Path.Combine(directory, ShortcutName));
        try
        {
            link.TargetPath = target;
            link.WorkingDirectory = targetDirectory;
            link.IconLocation = target;
            link.Save();
        }
        finally
        {
            if (System.Runtime.InteropServices.Marshal.IsComObject(link))
                System.Runtime.InteropServices.Marshal.ReleaseComObject(link);
        }
    }

    private static void RegisterUninstall(string targetDirectory)
    {
        using var key = Registry.LocalMachine.CreateSubKey(UninstallKey)
            ?? throw new InstallException("无法写入卸载信息。");
        key.SetValue("DisplayName", AppDisplayName);
        key.SetValue("DisplayVersion", Version);
        key.SetValue("DisplayIcon", Path.Combine(targetDirectory, LauncherExeName));
        key.SetValue("InstallLocation", NormalizeDirectoryPath(targetDirectory));
        key.SetValue("Publisher", Publisher);
        key.SetValue("UninstallString", $"\"{Path.Combine(targetDirectory, SetupExeName)}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);

        var estimatedSizeKb = (int)(GetDirectorySize(targetDirectory) / 1024);
        if (estimatedSizeKb > 0)
            key.SetValue("EstimatedSize", estimatedSizeKb, RegistryValueKind.DWord);
    }

    private static long GetDirectorySize(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Sum(file => new FileInfo(file).Length);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static string GetCommonDesktopDirectory() =>
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    private static string GetStartMenuDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            StartMenuFolderName);

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    /// <summary>规范化目录路径：转为绝对路径并去除尾部分隔符，用于存储与比较。</summary>
    private static string NormalizeDirectoryPath(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path); }
        catch (Exception) { }
    }
}