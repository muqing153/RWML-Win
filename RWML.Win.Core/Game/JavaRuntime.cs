using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rwml.Win.Core.Game;

/// <summary>Progress reported while a Java runtime is downloaded and unpacked.</summary>
public sealed record JavaProgress(string Stage, long Downloaded = 0, long Total = 0)
{
    public int Percent => Total > 0
        ? (int)Math.Clamp(Downloaded * 100 / Total, 0, 100)
        : 0;
}

/// <summary>
/// Locates and provisions the Java runtime RWML needs, including the system default configured
/// by the launcher. Game-local and cached runtimes are still available for offline installations.
/// </summary>
public static partial class JavaRuntime
{
    public const int RequiredFeatureVersion = 25;
    public const string RuntimeDirectoryName = "rwml-runtime";
    public const string RuntimeVersionFileName = "jre-version.txt";

    private const string AssetsApi =
        "https://api.adoptium.net/v3/assets/latest/{0}/hotspot"
        + "?os={1}&architecture={2}&image_type=jdk&vendor=eclipse&heap_size=normal";

    private const string BinaryApi =
        "https://api.adoptium.net/v3/binary/latest/{0}/ga/{1}/{2}/jdk/hotspot/normal/eclipse";

    private static readonly string[] MirrorRoots =
    {
        "https://mirrors.tuna.tsinghua.edu.cn/Adoptium",
        "http://mirrors.tuna.tsinghua.edu.cn/Adoptium",
    };

    private static readonly ConcurrentDictionary<string, int> VersionCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly HttpClient Client = CreateClient();

    /// <summary>Returns <c>bin\java.exe</c> when the directory is a usable Java home.</summary>
    public static string? JavaExecutable(string? home)
    {
        if (string.IsNullOrWhiteSpace(home))
        {
            return null;
        }

        var binary = Path.Combine(home, "bin", "java.exe");
        return File.Exists(binary) ? binary : null;
    }

    /// <summary>Feature version reported by <c>java -version</c>; -1 when it cannot be run.</summary>
    public static int VersionOf(string? home)
    {
        var java = JavaExecutable(home);
        if (java is null)
        {
            return -1;
        }

        var key = Path.GetFullPath(java);
        if (VersionCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var version = Probe(java);
        VersionCache[key] = version;
        return version;
    }

    /// <summary>The runtime installed by setup under <c>rwml-runtime</c>, when it is new enough.</summary>
    public static string? BundledHome(string gameDirectory, int required = RequiredFeatureVersion)
    {
        var runtime = Path.Combine(gameDirectory, RuntimeDirectoryName);
        if (!File.Exists(Path.Combine(runtime, RuntimeVersionFileName)))
        {
            return null;
        }

        foreach (var candidate in new[] { Path.Combine(runtime, "jdk-" + required), runtime })
        {
            if (VersionOf(candidate) >= required)
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Highest installed JVM that satisfies the requirement.</summary>
    public static string? BestSystemHome(int required = RequiredFeatureVersion)
    {
        string? best = null;
        var bestVersion = -1;
        foreach (var home in SystemHomes())
        {
            var version = VersionOf(home);
            if (version < required || version <= bestVersion)
            {
                continue;
            }

            best = home;
            bestVersion = version;
        }

        return best;
    }

    /// <summary>A runtime downloaded by RWML under <c>%USERPROFILE%\.rwml\jdk</c>.</summary>
    public static string? CachedHome(int required = RequiredFeatureVersion)
    {
        var home = CachedRoot(required);
        return VersionOf(home) >= required ? home : null;
    }

    public static string CachedRoot(int required) =>
        Path.Combine(CacheRoot(), "jdk", "temurin-" + required);

    /// <summary>Finds a runtime without touching the network.</summary>
    public static string NormalizeHome(string input)
    {
        var path = input.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Select a full Java installation path.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var leaf = Path.GetFileName(path);
        if (leaf.Equals("java.exe", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase))
            path = Path.GetDirectoryName(path) ?? path;
        if (Path.GetFileName(path).Equals("bin", StringComparison.OrdinalIgnoreCase))
            path = Path.GetDirectoryName(path) ?? path;
        return path;
    }

    public static string? ResolveForLaunch(string directory)
    {
        var settings = Rwml.Win.Core.Config.LauncherSettings.Load();
        var game = settings.FindGame(directory);
        var configured = game?.JavaHome ?? settings.GlobalJavaHome;
        if (configured is not null)
            return VersionOf(configured) >= RequiredFeatureVersion ? configured : null;
        return game is null ? Resolve(directory) : BestSystemHome() ?? CachedHome();
    }

    internal static Task<string> ProvisionForLaunchAsync(string directory,
        IProgress<JavaProgress>? progress, CancellationToken cancellationToken)
    {
        var settings = Rwml.Win.Core.Config.LauncherSettings.Load();
        var game = settings.FindGame(directory);
        var configured = game?.JavaHome ?? settings.GlobalJavaHome;
        if (configured is not null)
        {
            if (VersionOf(configured) < RequiredFeatureVersion)
                throw new InvalidOperationException("Java " + RequiredFeatureVersion
                    + " or newer is required at the configured path: " + configured);
            return Task.FromResult(configured);
        }

        return ProvisionAsync(game is null ? directory : Rwml.Win.Core.Config.LauncherSettings.DataRoot,
            progress: progress, cancellationToken: cancellationToken);
    }

    public static string? Resolve(string gameDirectory, int required = RequiredFeatureVersion) =>
        ManagedSystemHome(required)
        ?? BundledHome(gameDirectory, required)
        ?? BestSystemHome(required)
        ?? CachedHome(required);

    /// <summary>
    /// Returns a suitable runtime, downloading one when necessary. The game directory is used
    /// first so an installation prepared by setup never downloads anything.
    /// </summary>
    public static Task<string> ProvisionAsync(string gameDirectory,
        int required = RequiredFeatureVersion, IProgress<JavaProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ProvisionCoreAsync(gameDirectory, required, progress, cancellationToken, useSystem: true);

    /// <summary>
    /// Downloads Java and installs it into <c>&lt;game&gt;\rwml-runtime</c> so the first game
    /// launch does not need network access. Used by the optional installer step.
    /// </summary>
    public static async Task<string> ProvisionBundledAsync(string gameDirectory,
        int required = RequiredFeatureVersion, IProgress<JavaProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var existing = BundledHome(gameDirectory, required);
        if (existing is not null)
        {
            return existing;
        }

        var home = await ProvisionCoreAsync(gameDirectory, required, progress,
            cancellationToken, useSystem: false).ConfigureAwait(false);
        return InstallFromHome(gameDirectory, home, progress);
    }

    private static async Task<string> ProvisionCoreAsync(string gameDirectory, int required,
        IProgress<JavaProgress>? progress, CancellationToken cancellationToken, bool useSystem)
    {
        var resolved = useSystem
            ? Resolve(gameDirectory, required)
            : BundledHome(gameDirectory, required) ?? CachedHome(required);
        if (resolved is not null)
        {
            return resolved;
        }

        var target = CachedRoot(required);
        if (Directory.Exists(target))
        {
            TryDeleteDirectory(target);
        }

        var os = OperatingSystemName();
        var arch = ArchitectureName();

        progress?.Report(new JavaProgress("Preparing Java " + required));
        string? name = null;
        string? checksum = null;
        string? link = null;
        long size = -1;
        try
        {
            var document = await GetStringAsync(string.Format(AssetsApi, required, os, arch),
                cancellationToken).ConfigureAwait(false);
            if (Package(document) is { } package)
            {
                name = package.Name;
                checksum = package.Checksum;
                link = package.Link;
                size = package.Size;
            }
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException
                                            or JsonException or TaskCanceledException)
        {
            progress?.Report(new JavaProgress("Adoptium API is unavailable; continuing without it"));
        }

        var downloads = Path.Combine(CacheRoot(), "downloads");
        Directory.CreateDirectory(downloads);
        var archive = Path.Combine(downloads,
            FileName(name, link, required, os, arch));
        var staging = Path.Combine(CacheRoot(),
            "staging-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sources = Sources(required, os, arch, name, link);
            if (string.IsNullOrWhiteSpace(checksum))
            {
                // Without a published digest, refuse cleartext mirrors: the archive becomes code.
                sources.RemoveAll(source => source.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
            }

            Exception? failure = null;
            foreach (var source in sources)
            {
                try
                {
                    await DownloadAsync(source, archive, checksum, size, progress, cancellationToken)
                        .ConfigureAwait(false);
                    failure = null;
                    break;
                }
                catch (Exception attempt) when (attempt is HttpRequestException or IOException
                                                    or OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }

                    failure = attempt;
                    progress?.Report(new JavaProgress("Download failed, trying another source"));
                }
            }

            if (failure is not null)
            {
                throw new IOException("Could not download Java " + required + ": " + failure.Message, failure);
            }

            progress?.Report(new JavaProgress("Extracting Java " + required));
            Directory.CreateDirectory(staging);
            ExtractArchive(archive, staging);
            var extracted = FindJavaHome(staging)
                ?? throw new IOException("The downloaded archive did not contain a Java runtime.");
            var version = VersionOf(extracted);
            if (version < required)
            {
                throw new IOException("The downloaded runtime reports "
                    + (version < 0 ? "no usable version" : "Java " + version)
                    + " but Java " + required + " was expected.");
            }

            TryDeleteDirectory(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            MoveOrCopy(extracted, target);
            progress?.Report(new JavaProgress("Java " + version + " is ready"));
            return target;
        }
        catch
        {
            TryDeleteDirectory(target);
            throw;
        }
        finally
        {
            TryDeleteDirectory(staging);
            TryDeleteFile(archive);
        }
    }

    /// <summary>
    /// Installs a Java archive (for example the runtime bundled by setup) into
    /// <c>rwml-runtime\jdk-&lt;feature&gt;</c> and writes the version marker.
    /// </summary>
    public static string InstallBundled(string gameDirectory, string archivePath,
        int expected = RequiredFeatureVersion, Action<string>? log = null)
    {
        var root = Path.Combine(gameDirectory, RuntimeDirectoryName);
        var staging = root + ".new";
        TryDeleteDirectory(staging);
        Directory.CreateDirectory(staging);
        log?.Invoke("Extracting the bundled Java runtime...");
        try
        {
            ExtractArchive(archivePath, staging);
            var javaHome = FindJavaHome(staging)
                ?? throw new InvalidOperationException(
                    "The bundled Java runtime has no bin\\java.exe.");
            var feature = FeatureOf(javaHome, expected);
            var normalized = Path.Combine(staging, "jdk-" + feature);
            if (!PathsEqual(javaHome, staging) && !PathsEqual(javaHome, normalized))
            {
                TryDeleteDirectory(normalized);
                Directory.Move(javaHome, normalized);
            }

            File.WriteAllText(Path.Combine(staging, RuntimeVersionFileName),
                feature.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new UTF8Encoding(false));

            TryDeleteDirectory(root);
            Directory.Move(staging, root);
            log?.Invoke("Installed the bundled Java " + feature + " runtime.");
            return Path.Combine(root, "jdk-" + feature);
        }
        catch
        {
            TryDeleteDirectory(staging);
            throw;
        }
    }

    /// <summary>
    /// Copies an already available Java home into <c>rwml-runtime\jdk-&lt;feature&gt;</c> and
    /// writes the version marker. No download is performed.
    /// </summary>
    public static string InstallFromHome(string gameDirectory, string javaHome,
        IProgress<JavaProgress>? progress = null)
    {
        var source = FindJavaHome(javaHome)
            ?? throw new InvalidOperationException("The Java runtime has no bin\\java.exe.");
        var feature = FeatureOf(source, RequiredFeatureVersion);
        var root = Path.Combine(gameDirectory, RuntimeDirectoryName);
        var staging = root + ".new";
        TryDeleteDirectory(staging);
        Directory.CreateDirectory(staging);
        progress?.Report(new JavaProgress("Installing Java " + feature));
        try
        {
            var normalized = Path.Combine(staging, "jdk-" + feature);
            CopyDirectory(source, normalized);
            File.WriteAllText(Path.Combine(staging, RuntimeVersionFileName),
                feature.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new UTF8Encoding(false));
            TryDeleteDirectory(root);
            Directory.Move(staging, root);
            progress?.Report(new JavaProgress("Java " + feature + " is ready"));
            return Path.Combine(root, "jdk-" + feature);
        }
        catch
        {
            TryDeleteDirectory(staging);
            throw;
        }
    }

    /// <summary>Removes the runtime installed by setup, if it is marked as bundled.</summary>
    public static void RemoveBundled(string gameDirectory, Action<string>? log = null)
    {
        var root = Path.Combine(gameDirectory, RuntimeDirectoryName);
        if (!File.Exists(Path.Combine(root, RuntimeVersionFileName)))
        {
            return;
        }

        try
        {
            Directory.Delete(root, true);
            log?.Invoke("Removed the bundled Java runtime.");
        }
        catch (Exception)
        {
            log?.Invoke("The bundled Java runtime could not be removed; delete rwml-runtime manually.");
        }
    }

    /// <summary>Reads the feature version from a JDK's <c>release</c> file.</summary>
    public static int FeatureOf(string javaHome, int fallback = RequiredFeatureVersion)
    {
        var release = Path.Combine(javaHome, "release");
        if (File.Exists(release))
        {
            foreach (var line in File.ReadLines(release))
            {
                if (!line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal))
                {
                    continue;
                }

                var value = line["JAVA_VERSION=".Length..].Trim().Trim('"');
                var feature = ParseFeatureVersion(value);
                if (feature > 0)
                {
                    return feature;
                }
            }
        }

        return fallback;
    }

    /// <summary>Extracts a ZIP archive, rejecting entries that escape the destination.</summary>
    public static void ExtractArchive(string archivePath, string destination)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var root = Path.GetFullPath(destination);
        var rootWithSeparator = root.TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (name.Length == 0)
            {
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.Equals(root, StringComparison.OrdinalIgnoreCase)
                && !target.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("The Java archive contains an unsafe path: " + entry.FullName);
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    /// <summary>Finds the JDK home inside an extracted archive.</summary>
    public static string? FindJavaHome(string root) => FindJavaHome(root, 0);

    private static string? FindJavaHome(string root, int depth)
    {
        if (!Directory.Exists(root))
        {
            return null;
        }

        if (JavaExecutable(root) is not null)
        {
            return root;
        }

        if (depth >= 3)
        {
            return null;
        }

        foreach (var child in Directory.GetDirectories(root))
        {
            var found = FindJavaHome(child, depth + 1);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static IEnumerable<string> SystemHomes()
    {
        var homes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AddHome(homes, Environment.GetEnvironmentVariable("JAVA_HOME"));
        AddHome(homes, Environment.GetEnvironmentVariable("JAVA_HOME", EnvironmentVariableTarget.Machine));
        var processPath = Environment.GetEnvironmentVariable("PATH");
        var machinePath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine);
        foreach (var home in PathHomes(processPath).Concat(PathHomes(machinePath)))
        {
            AddHome(homes, home);
        }

        foreach (var home in RegistryHomes())
        {
            AddHome(homes, home);
        }

        foreach (var home in CommonHomes())
        {
            AddHome(homes, home);
        }

        return homes.Values;
    }

    private static IEnumerable<string> PathHomes(string? path)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(path))
        {
            return result;
        }

        foreach (var entry in path.Split(Path.PathSeparator))
        {
            var directory = entry.Trim().Trim('"');
            if (directory.Length == 0 || !File.Exists(Path.Combine(directory, "java.exe")))
            {
                continue;
            }

            var home = Directory.GetParent(directory)?.FullName;
            if (home is not null)
            {
                result.Add(home);
            }
        }

        return result;
    }

    private static IEnumerable<string> RegistryHomes()
    {
        var result = new List<string>();
        var keys = new[]
        {
            @"SOFTWARE\JavaSoft\JDK",
            @"SOFTWARE\JavaSoft\JRE",
            @"SOFTWARE\Eclipse Adoptium\JDK",
            @"SOFTWARE\Microsoft\JDK",
            @"SOFTWARE\Azul Systems\Zulu",
            @"SOFTWARE\BellSoft\LibericaJDK",
            @"SOFTWARE\WOW6432Node\JavaSoft\JDK",
        };

        foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine,
                     Microsoft.Win32.Registry.CurrentUser })
        {
            foreach (var keyPath in keys)
            {
                try
                {
                    using var key = hive.OpenSubKey(keyPath);
                    if (key is null)
                    {
                        continue;
                    }

                    foreach (var name in key.GetSubKeyNames())
                    {
                        using var entry = key.OpenSubKey(name);
                        if (entry?.GetValue("JavaHome") is string home
                            && !string.IsNullOrWhiteSpace(home))
                        {
                            result.Add(home);
                        }
                    }
                }
                catch (Exception)
                {
                    // Ignore locked or malformed keys like the original installer.
                }
            }
        }

        return result;
    }

    private static IEnumerable<string> CommonHomes()
    {
        var roots = new List<string>();
        AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles"), "Java");
        AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles"), "Eclipse Adoptium");
        AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles"), "Microsoft");
        AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles"), "BellSoft");
        AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles"), "Zulu");
        AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles"), "Amazon Corretto");
        AddRoot(roots, Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            Path.Combine("Programs", "Eclipse Adoptium"));
        AddRoot(roots, Environment.GetEnvironmentVariable("USERPROFILE"), ".jdks");

        var result = new List<string>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var child in Directory.GetDirectories(root))
            {
                result.Add(child);
                var bundle = Path.Combine(child, "Contents", "Home");
                if (Directory.Exists(bundle))
                {
                    result.Add(bundle);
                }
            }
        }

        return result;
    }

    private static void AddHome(Dictionary<string, string> homes, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var home = value.Trim();
        if (!Directory.Exists(home))
        {
            return;
        }

        if (Path.GetFileName(home).Equals("bin", StringComparison.OrdinalIgnoreCase))
        {
            home = Directory.GetParent(home)?.FullName ?? home;
        }

        if (JavaExecutable(home) is null)
        {
            return;
        }

        homes[Path.GetFullPath(home).TrimEnd(Path.DirectorySeparatorChar)] = home;
    }

    private static void AddRoot(List<string> roots, string? basePath, string relative)
    {
        if (!string.IsNullOrWhiteSpace(basePath))
        {
            roots.Add(Path.Combine(basePath.Trim(), relative));
        }
    }

    private static string CacheRoot()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            try
            {
                var root = Path.Combine(profile, ".rwml");
                Directory.CreateDirectory(root);
                return root;
            }
            catch (Exception)
            {
                // Fall through to the temporary directory.
            }
        }

        return Path.Combine(Path.GetTempPath(), "rwml-cache");
    }

    private static int Probe(string java)
    {
        try
        {
            var start = new ProcessStartInfo(java)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("-version");
            using var process = Process.Start(start);
            if (process is null)
            {
                return -1;
            }

            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15_000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                }

                return -1;
            }

            return ParseVersionOutput(output);
        }
        catch (Exception)
        {
            return -1;
        }
    }

    /// <summary>Reads the feature version from <c>java -version</c> output.</summary>
    public static int ParseVersionOutput(string? output)
    {
        if (string.IsNullOrEmpty(output))
        {
            return -1;
        }

        var marker = output.IndexOf("version \"", StringComparison.Ordinal);
        var start = marker >= 0 ? marker + "version \"".Length : output.IndexOf('"') + 1;
        if (start <= 0)
        {
            return -1;
        }

        var end = output.IndexOf('"', start);
        return end < 0 ? -1 : ParseFeatureVersion(output[start..end]);
    }

    /// <summary>Parses a Java version string such as <c>25</c>, <c>25.0.5</c> or <c>1.8.0_392</c>.</summary>
    public static int ParseFeatureVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return -1;
        }

        var parts = value.Trim().Split(new[] { '.', '-', '_', '+' },
            StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !int.TryParse(parts[0], out var major))
        {
            return -1;
        }

        if (major == 1 && parts.Length > 1 && int.TryParse(parts[1], out var legacy))
        {
            return legacy;
        }

        return major;
    }

    private static string OperatingSystemName()
    {
        if (OperatingSystem.IsWindows())
        {
            return "windows";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "mac";
        }

        return "linux";
    }

    private static string ArchitectureName() =>
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm64 => "aarch64",
            System.Runtime.InteropServices.Architecture.X86 => "x32",
            var value => value.ToString().ToLowerInvariant(),
        };

    private static List<string> Sources(int required, string os, string arch,
        string? packageName, string? officialLink)
    {
        var sources = new List<string>();
        if (!string.IsNullOrWhiteSpace(packageName) && os == "windows")
        {
            foreach (var root in MirrorRoots)
            {
                sources.Add(root + "/" + required + "/jdk/" + arch + "/" + os + "/" + packageName);
            }
        }

        if (!string.IsNullOrWhiteSpace(officialLink))
        {
            sources.Add(officialLink);
        }
        else
        {
            sources.Add(string.Format(BinaryApi, required, os, arch));
        }

        return sources;
    }

    private static string FileName(string? packageName, string? link, int required,
        string os, string arch)
    {
        if (!string.IsNullOrWhiteSpace(packageName))
        {
            return packageName;
        }

        if (!string.IsNullOrWhiteSpace(link))
        {
            var name = link[(link.LastIndexOf('/') + 1)..];
            var query = name.IndexOf('?');
            if (query >= 0)
            {
                name = name[..query];
            }

            if (name.Contains('.', StringComparison.Ordinal))
            {
                return name;
            }
        }

        return "jdk-" + required + "-" + os + "-" + arch
            + (os == "windows" ? ".zip" : ".tar.gz");
    }

    private static async Task DownloadAsync(string url, string target, string? checksum,
        long size, IProgress<JavaProgress>? progress, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new IOException("Invalid Java download address: " + url);
        }

        progress?.Report(new JavaProgress("Downloading Java from " + uri.Host, 0,
            Math.Max(size, 0)));
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new IOException("Downloading " + url + " returned HTTP " + (int)response.StatusCode);
        }

        var total = response.Content.Headers.ContentLength ?? size;
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var output = File.Create(target);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        long received = 0;
        var lastReport = 0L;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                .ConfigureAwait(false);
            digest.AppendData(buffer, 0, read);
            received += read;
            if (received - lastReport >= 4L * 1024 * 1024)
            {
                lastReport = received;
                progress?.Report(new JavaProgress("Downloading Java", received, total));
            }
        }

        if (total > 0 && received != total)
        {
            throw new IOException("The Java download ended after " + received + " of " + total
                + " bytes.");
        }

        var actual = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(checksum)
            && !actual.Equals(checksum.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The Java download failed SHA-256 verification; it was discarded.");
        }

        progress?.Report(new JavaProgress("Downloaded Java", received, total));
    }

    private static async Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await Client.GetAsync(url, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("HTTP " + (int)response.StatusCode + " from " + url);
        }

        return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
    }

    private sealed record ReleasePackage(string? Name, string? Checksum, string? Link, long Size);

    private static ReleasePackage? Package(string json, string assetType = "package")
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array
            || document.RootElement.GetArrayLength() == 0)
        {
            return null;
        }

        var root = document.RootElement[0];
        if (!root.TryGetProperty("binary", out var binary)
            || !binary.TryGetProperty(assetType, out var package)
            || package.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return new ReleasePackage(
            Text(package, "name"),
            Text(package, "checksum"),
            Text(package, "link"),
            package.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes)
                ? bytes
                : -1);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static HttpClient CreateClient()
    {
        var handler = new System.Net.Http.SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20),
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(30),
        };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("rwml-windows", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    private static void MoveOrCopy(string source, string target)
    {
        try
        {
            Directory.Move(source, target);
        }
        catch (IOException)
        {
            CopyDirectory(source, target);
            TryDeleteDirectory(source);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception)
        {
            // A leftover staging directory is replaced on the next attempt.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
        }
    }
}
