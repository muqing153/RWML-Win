using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rwml.Win.Core;
using Rwml.Win.Launcher.Localization;

namespace Rwml.Win.Launcher.Services;

internal static class LauncherUpdate
{
    internal const string ReleasesUrl = "https://github.com/muqing153/RWML-Win/releases";
    private const string LatestUrl = "https://api.github.com/repos/muqing153/RWML-Win/releases/latest";
    private const string PackageName = "RWML-Win-x64.msi";
    private static readonly HttpClient Client = new();
    internal sealed record Release(Version Version, string Page, Uri? Package, long Size, string? Sha256);

    internal static async Task<Release?> CheckAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        request.Headers.UserAgent.ParseAdd("RWML-Win-Updater");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
        return ReadRelease(document.RootElement, AppInfo.SoftwareVersion);
    }

    internal static Release? ReadRelease(JsonElement json, string current)
    {
        if (json.GetProperty("draft").GetBoolean() || json.GetProperty("prerelease").GetBoolean()) return null;
        var tag = json.GetProperty("tag_name").GetString() ?? string.Empty;
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)
            || !Version.TryParse(current.Split('+', '-')[0], out var installed))
            throw new InvalidDataException(Strings.UpdateInvalidVersion);
        if (version <= installed) return null;

        var page = ReleasesUrl + "/tag/" + Uri.EscapeDataString(tag);
        foreach (var asset in json.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != PackageName
                || asset.GetProperty("state").GetString() != "uploaded"
                || !asset.TryGetProperty("digest", out var digestProperty)) continue;

            var digest = digestProperty.GetString();
            var size = asset.GetProperty("size").GetInt64();
            if (digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.Ordinal)
                && digest[7..].All(Uri.IsHexDigit) && size > 0)
            {
                var url = new Uri(ReleasesUrl + "/download/" + Uri.EscapeDataString(tag) + "/" + PackageName);
                return new Release(version, page, url, size, digest[7..]);
            }
        }

        return new Release(version, page, null, 0, null);
    }

    internal static bool GameInUse()
    {
        if (!Mutex.TryOpenExisting(@"Local\RWML.Win.Game.v1", out var running)) return false;
        running.Dispose();
        return true;
    }

    internal static async Task<string> DownloadAsync(Release release, IProgress<long> progress, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("RWML-Win-update-").FullName;
        var path = Path.Combine(directory, PackageName);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            var token = timeout.Token;
            using var response = await Client.GetAsync(release.Package!, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                long received = 0;
                int count;
                while ((count = await input.ReadAsync(buffer.AsMemory(), token)) > 0)
                {
                    received += count;
                    if (received > release.Size) throw new InvalidDataException(Strings.UpdateInvalidPackage);
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    hash.AppendData(buffer, 0, count);
                    progress.Report(received);
                }
                if (received != release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Strings.UpdateInvalidPackage);
            }

            using var verifier = StartWorker(path, release, install: false);
            await verifier.WaitForExitAsync(token);
            if (verifier.ExitCode != 0) throw new InvalidDataException(Strings.UpdateInvalidPackage);
            return path;
        }
        catch
        {
            DeletePackage(path);
            throw;
        }
    }

    internal static void InstallAfterExit(string path, Release release)
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "RWML.Launcher.exe")))
            throw new IOException(Strings.UpdateInstallFailed);
        using var worker = StartWorker(path, release, install: true);
    }

    internal static void DeletePackage(string path)
    {
        try
        {
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning(failure.Message);
        }
    }

    private static Process StartWorker(string path, Release release, bool install)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var start = new ProcessStartInfo(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(path)!,
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(WorkerScript)) })
            start.ArgumentList.Add(argument);

        start.Environment.Remove("PSModulePath");
        start.Environment["RWML_UPDATE_PATH"] = path;
        start.Environment["RWML_UPDATE_HASH"] = release.Sha256!;
        start.Environment["RWML_UPDATE_VERSION"] = release.Version.ToString();
        start.Environment["RWML_UPDATE_INSTALL"] = install ? "1" : "0";
        start.Environment["RWML_UPDATE_PARENT"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["RWML_UPDATE_LAUNCHER"] = Path.Combine(AppContext.BaseDirectory, "RWML.Launcher.exe");
        start.Environment["RWML_UPDATE_ERROR"] = Strings.UpdateInstallFailed;
        start.Environment["RWML_UPDATE_REBOOT"] = Strings.UpdateRebootRequired;

        return Process.Start(start) ?? throw new IOException(Strings.UpdateInstallFailed);
    }

    // This process runs outside the installation directory and stays unelevated.
    private const string WorkerScript = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $package = $env:RWML_UPDATE_PATH
        $expectedHash = $env:RWML_UPDATE_HASH
        $expectedVersion = [version]$env:RWML_UPDATE_VERSION
        $install = $env:RWML_UPDATE_INSTALL -eq '1'
        $parentId = [int]$env:RWML_UPDATE_PARENT
        $launcher = $env:RWML_UPDATE_LAUNCHER
        $errorText = $env:RWML_UPDATE_ERROR
        $rebootText = $env:RWML_UPDATE_REBOOT
        $updateDir = [IO.Path]::GetDirectoryName($package)
        $log = Join-Path $updateDir 'install.log'
        Get-ChildItem Env:RWML_UPDATE_* | ForEach-Object { Remove-Item -LiteralPath ('Env:' + $_.Name) }
        $failure = $null
        $parentExited = $false
        $packageHandle = $null
        try {
            if ($install) {
                $parent = Get-Process -Id $parentId -ErrorAction SilentlyContinue
                if ($parent -and !$parent.WaitForExit(60000)) { throw 'The launcher did not exit.' }
                $parentExited = $true
            }
            $packageHandle = [IO.File]::Open($package, 'Open', 'Read', 'Read')
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $actualHash = [BitConverter]::ToString($sha.ComputeHash($packageHandle)).Replace('-', '') }
            finally { $sha.Dispose() }
            Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1')
            if ($actualHash -ne $expectedHash -or
                (Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $package).Status -ne 'Valid') {
                throw 'Invalid package hash or Authenticode signature.'
            }
            if (!$install) { exit 0 }
            $exclusive = $false
            $update = [Threading.Mutex]::new($false, 'Local\RWML.Win.GameUpdate.v1', [ref]$exclusive)
            $available = $false
            $game = $null
            try {
                if (!$exclusive) { throw 'RWML-Win is already being updated.' }
                $game = [Threading.Mutex]::new($false, 'Local\RWML.Win.Game.v1', [ref]$available)
                if (!$available) { throw 'A game is running.' }
                $installer = Join-Path ([Environment]::SystemDirectory) 'msiexec.exe'
                $arguments = '/i "{0}" /quiet /norestart /l*v "{1}"' -f $package, $log
                $result = Start-Process -FilePath $installer -ArgumentList $arguments -Verb RunAs -Wait -PassThru
                if ($result.ExitCode -eq 3010) { throw $rebootText }
                if ($result.ExitCode -ne 0) { throw ('Windows Installer exit code: ' + $result.ExitCode) }
                $installed = [Diagnostics.FileVersionInfo]::GetVersionInfo($launcher).ProductVersion
                if ([version](($installed -split '[+-]')[0]) -lt $expectedVersion) {
                    throw 'The launcher version did not change at the original installation path.'
                }
            } finally {
                if ($game) { $game.Dispose() }
                $update.Dispose()
            }
        } catch {
            if (!$install) { exit 1 }
            $failure = $_.Exception.Message
        } finally {
            if ($packageHandle) { $packageHandle.Dispose() }
        }
        if ($parentExited -and (Test-Path -LiteralPath $launcher -PathType Leaf)) {
            try { Start-Process -FilePath $launcher -WorkingDirectory ([IO.Path]::GetDirectoryName($launcher)) }
            catch { $failure = $_.Exception.Message }
        }
        if ($failure) {
            Add-Type -AssemblyName System.Windows.Forms
            [void][Windows.Forms.MessageBox]::Show($errorText + "`n" + $failure + "`n" + $log, 'RWML-Win')
            exit 1
        }
        Remove-Item -LiteralPath $package, $log -ErrorAction SilentlyContinue
        [IO.Directory]::Delete($updateDir)
        """;
}
