using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace Rwml.Win.Setup.Services;

internal static class DesktopRuntimeInstaller
{
    private const string ReleaseMetadata =
        "https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json";
    private const int RestartRequired = 3010;
    private static readonly HttpClient Client = new();

    internal readonly record struct ProgressUpdate(string Message, double? Percent = null);

    public static bool IsInstalled()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var x64 = machine.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64");
        var defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        if (RuntimeInformation.OSArchitecture == Architecture.Arm64)
        {
            defaultRoot = Path.Combine(defaultRoot, "x64");
        }

        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT_X64")
            ?? Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            return HasDesktopRuntime(root);
        }

        return HasDesktopRuntime(x64?.GetValue("InstallLocation") as string ?? defaultRoot);
    }

    private static bool HasDesktopRuntime(string root)
    {
        var host = Path.Combine(root, "dotnet.exe");
        if (!File.Exists(host))
        {
            return false;
        }

        using var stream = File.OpenRead(host);
        using var executable = new PEReader(stream);
        return executable.PEHeaders.CoffHeader.Machine == Machine.Amd64
            && HasFramework(root, "Microsoft.WindowsDesktop.App", "PresentationFramework.dll")
            && HasFramework(root, "Microsoft.NETCore.App", "coreclr.dll");
    }

    private static bool HasFramework(string root, string framework, string requiredFile)
    {
        var shared = Path.Combine(root, "shared", framework);
        return Directory.Exists(shared) && Directory.EnumerateDirectories(shared, "10.0.*").Any(directory =>
            Version.TryParse(Path.GetFileName(directory), out var version)
            && version is { Major: 10, Minor: 0, Build: >= 0 }
            && File.Exists(Path.Combine(directory, requiredFile)));
    }

    // Returns false if Windows requires a reboot before the runtime can be used.
    public static async Task<bool> InstallAsync(IProgress<ProgressUpdate> progress,
        CancellationToken cancellationToken)
    {
        using var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        downloadTimeout.CancelAfter(TimeSpan.FromMinutes(5));
        var downloadToken = downloadTimeout.Token;
        var directory = Directory.CreateTempSubdirectory("rwml-dotnet-");
        var installer = Path.Combine(directory.FullName, "windowsdesktop-runtime-win-x64.exe");

        try
        {
            progress.Report(new("正在获取 .NET 10 Desktop Runtime 下载地址…"));
            using var metadata = await Client.GetStreamAsync(ReleaseMetadata, downloadToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(metadata, cancellationToken: downloadToken)
                .ConfigureAwait(false);
            var releases = document.RootElement;
            var latest = releases.GetProperty("latest-release").GetString();
            var release = releases.GetProperty("releases").EnumerateArray()
                .First(item => item.GetProperty("release-version").GetString() == latest);
            var package = release.GetProperty("windowsdesktop").GetProperty("files").EnumerateArray()
                .First(file => file.GetProperty("name").GetString() == "windowsdesktop-runtime-win-x64.exe");
            var url = new Uri(package.GetProperty("url").GetString()!);
            if (url.Scheme != Uri.UriSchemeHttps || url.Host != "builds.dotnet.microsoft.com")
            {
                throw new InvalidDataException("微软发布清单返回了意外的下载地址。");
            }

            var hash = package.GetProperty("hash").GetString();
            await DownloadAsync(url, installer, hash, progress, downloadToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsInstalled())
            {
                return true;
            }

            progress.Report(new("正在安装 .NET 10 Desktop Runtime。请留意 Windows 权限提示及微软安装进度。"));
            using var process = Process.Start(new ProcessStartInfo(installer, "/install /passive /norestart")
            {
                UseShellExecute = true,
                Verb = "runas"
            }) ?? throw new InvalidOperationException("无法启动微软运行时安装程序。");
            await process.WaitForExitAsync().ConfigureAwait(false);

            if (process.ExitCode is not (0 or RestartRequired))
            {
                throw new InvalidOperationException($"微软运行时安装程序退出，错误代码 {process.ExitCode}。");
            }

            if (IsInstalled())
            {
                return true;
            }

            if (process.ExitCode == RestartRequired)
            {
                return false;
            }

            throw new InvalidOperationException("安装结束后仍未检测到 x64 .NET 10 Desktop Runtime。");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("下载 .NET 10 Desktop Runtime 超时，请检查网络后重试。");
        }
        finally
        {
            try
            {
                File.Delete(installer);
                directory.Delete();
            }
            catch (IOException)
            {
                // The installer or antivirus may still hold the temporary file.
            }
            catch (UnauthorizedAccessException)
            {
                // Cleanup should not hide the installation result.
            }
        }
    }

    private static async Task DownloadAsync(Uri url, string installer, string? expectedHash,
        IProgress<ProgressUpdate> progress, CancellationToken cancellationToken)
    {
        const string message = "正在下载 .NET 10 Desktop Runtime…";
        progress.Report(new(message));
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = File.Create(installer);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        var buffer = new byte[128 * 1024];
        long downloaded = 0;
        var lastPercent = -1;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, read);
            downloaded += read;
            if (length is > 0)
            {
                var percent = (int)Math.Min(100, downloaded * 100d / length.Value);
                if (percent != lastPercent)
                {
                    progress.Report(new(message, percent));
                    lastPercent = percent;
                }
            }
        }

        if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("运行时安装包的 SHA-512 校验失败。");
        }
    }
}
