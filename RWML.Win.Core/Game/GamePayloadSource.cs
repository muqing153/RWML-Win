using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Rwml.Win.Core.Game;

/// <summary>Progress of a GitHub release download.</summary>
public sealed record PayloadProgress(string Stage, long Downloaded = 0, long Total = 0)
{
    public int Percent => Total > 0
        ? (int)Math.Clamp(Downloaded * 100 / Total, 0, 100)
        : 0;
}

/// <summary>A verified RWML engine payload ready to be installed.</summary>
public sealed record GamePayload(string Path, string Version, string Sha256)
{
    public long Size => File.Exists(Path) ? new FileInfo(Path).Length : 0;
}

/// <summary>
/// Downloads <c>game-lib.jar</c> from the official RWML GitHub releases. The checksum published
/// in <c>SHA256SUMS.txt</c> is mandatory: an archive without a matching digest is deleted rather
/// than installed.
/// </summary>
public static class GamePayloadSource
{
    public const string Repository = "RWPP-Team/RWML";
    public const string JarAsset = "game-lib.jar";
    public const string SumsAsset = "SHA256SUMS.txt";

    private const string LatestApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private const string TagApi = "https://api.github.com/repos/" + Repository + "/releases/tags/{0}";
    private const long MaxJarBytes = 256L * 1024 * 1024;
    private const long MaxSumsBytes = 1024 * 1024;

    private static readonly HttpClient Client = CreateClient();

    public static bool CanDownload => true;

    /// <summary>Downloads the newest release, or a specific tag when one is supplied.</summary>
    public static async Task<GamePayload> DownloadAsync(string? tag,
        IProgress<PayloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        progress?.Report(new PayloadProgress("Reading the RWML release"));
        var release = await ReadReleaseAsync(tag, cancellationToken).ConfigureAwait(false);
        if (release.Jar is null)
        {
            throw new InvalidOperationException("The RWML release " + release.Version
                + " has no " + JarAsset + " asset.");
        }

        if (release.Sums is null)
        {
            throw new InvalidOperationException("The RWML release " + release.Version
                + " has no " + SumsAsset + " asset; refusing to install an unverified payload.");
        }

        var directory = CacheDirectory(release.Version);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, JarAsset);

        var sums = await ReadTextAsync(release.Sums, MaxSumsBytes, "SHA256SUMS", progress,
            cancellationToken).ConfigureAwait(false);
        var expected = ParseSums(sums, JarAsset)
            ?? throw new InvalidOperationException("SHA256SUMS.txt does not list " + JarAsset + ".");

        if (File.Exists(target))
        {
            var cached = GameInstaller.Sha256(target);
            if (cached.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                GameInstaller.ValidatePayload(target);
                progress?.Report(new PayloadProgress("Using the downloaded payload"));
                return new GamePayload(target, JarVersionOfOrRelease(target, release.Version), expected);
            }

            TryDelete(target);
        }

        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await DownloadFileAsync(release.Jar.Url, temporary, release.Jar.Size, expected,
                progress, cancellationToken).ConfigureAwait(false);
            GameInstaller.ValidatePayload(temporary);
            File.Move(temporary, target, overwrite: true);
            progress?.Report(new PayloadProgress("Payload verified"));
            return new GamePayload(target, JarVersionOfOrRelease(target, release.Version), expected);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    /// <summary>Verifies a local jar and returns its identity. No network access is used.</summary>
    public static GamePayload UseLocal(string jarPath)
    {
        var full = Path.GetFullPath(jarPath);
        GameInstaller.ValidatePayload(full);
        return new GamePayload(full, JarVersion.Read(full), GameInstaller.Sha256(full));
    }

    /// <summary>Logical name of the engine jar embedded in the installer (see the Setup project).</summary>
    public const string EmbeddedResourceName = "game-lib.jar";

    /// <summary>True when this build carries <c>game-lib.jar</c> as an embedded resource.</summary>
    public static bool HasEmbedded(Assembly? assembly = null) =>
        Resource(assembly ?? EntryAssembly(), EmbeddedResourceName) is not null;

    /// <summary>
    /// Materialises the embedded engine jar to a temporary file and verifies it. This lets the
    /// slim installer work offline without a GitHub download.
    /// </summary>
    public static GamePayload? FromEmbedded(Assembly? assembly = null)
    {
        using var stream = Resource(assembly ?? EntryAssembly(), EmbeddedResourceName);
        if (stream is null)
        {
            return null;
        }

        var directory = Path.Combine(Path.GetTempPath(),
            "rwml-embedded-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, JarAsset);
        using (var output = File.Create(path))
        {
            stream.CopyTo(output);
        }

        GameInstaller.ValidatePayload(path);
        return new GamePayload(path, JarVersion.Read(path), GameInstaller.Sha256(path));
    }

    private static Assembly EntryAssembly() =>
        Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

    private static Stream? Resource(Assembly assembly, string name) =>
        assembly.GetManifestResourceStream(name);

    public static string ParseSums(string text, string name)
    {
        foreach (var line in text.Split('\n'))
        {
            var value = line.Trim();
            if (value.Length == 0 || value.StartsWith("#", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            var file = parts[^1].TrimStart('*').Trim();
            if (!file.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var hash = parts[0].Trim();
            if (hash.Length == 64 && hash.All(character => Uri.IsHexDigit(character)))
            {
                return hash.ToLowerInvariant();
            }
        }

        throw new InvalidOperationException("No SHA-256 digest for " + name + " was published.");
    }

    private static async Task<Release> ReadReleaseAsync(string? tag,
        CancellationToken cancellationToken)
    {
        var url = string.IsNullOrWhiteSpace(tag)
            ? LatestApi
            : string.Format(TagApi, Uri.EscapeDataString(tag.Trim()));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("The RWML release '" + tag + "' was not found.");
        }

        if (response.StatusCode == (HttpStatusCode)403
            && response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining)
            && remaining.FirstOrDefault() == "0")
        {
            throw new InvalidOperationException(
                "GitHub rate-limited the release check. Try again later or choose a local game-lib.jar.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("GitHub returned HTTP "
                + (int)response.StatusCode + " while reading the RWML release.");
        }

        var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var version = Text(root, "tag_name");
        if (string.IsNullOrWhiteSpace(version))
        {
            throw new InvalidOperationException("The GitHub release has no tag.");
        }

        Asset? jar = null;
        Asset? sums = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = Text(asset, "name");
                var link = Text(asset, "browser_download_url");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(link))
                {
                    continue;
                }

                var item = new Asset(link,
                    asset.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes)
                        ? bytes
                        : -1);
                if (name.Equals(JarAsset, StringComparison.OrdinalIgnoreCase))
                {
                    jar = item;
                }
                else if (name.Equals(SumsAsset, StringComparison.OrdinalIgnoreCase))
                {
                    sums = item;
                }
            }
        }

        return new Release(version, jar, sums);
    }

    private static async Task<string> ReadTextAsync(Asset asset, long limit, string description,
        IProgress<PayloadProgress>? progress, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri)
            || !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The " + description + " address is not HTTPS.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await Client.GetAsync(uri, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Downloading " + description + " returned HTTP "
                + (int)response.StatusCode + ".");
        }

        var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (Encoding.UTF8.GetByteCount(text) > limit)
        {
            throw new InvalidOperationException("The " + description + " document is too large.");
        }

        return text;
    }

    private static async Task DownloadFileAsync(string url, string target, long size,
        string expectedSha256, IProgress<PayloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The payload address is not HTTPS.");
        }

        progress?.Report(new PayloadProgress("Downloading game-lib.jar", 0, Math.Max(size, 0)));
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Downloading game-lib.jar returned HTTP "
                + (int)response.StatusCode + ".");
        }

        var total = response.Content.Headers.ContentLength ?? size;
        if (total > MaxJarBytes)
        {
            throw new InvalidOperationException("The game-lib.jar download is larger than 256 MiB.");
        }

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var output = File.Create(target);
        using var digest = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        long received = 0;
        var reported = 0L;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            received += read;
            if (received > MaxJarBytes)
            {
                throw new InvalidOperationException("The game-lib.jar download is larger than 256 MiB.");
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                .ConfigureAwait(false);
            digest.AppendData(buffer, 0, read);
            if (received - reported >= 512 * 1024)
            {
                reported = received;
                progress?.Report(new PayloadProgress("Downloading game-lib.jar", received, total));
            }
        }

        if (total > 0 && received != total)
        {
            throw new InvalidOperationException("The game-lib.jar download ended after " + received
                + " of " + total + " bytes.");
        }

        var actual = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
        if (!actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The game-lib.jar download failed SHA-256 verification; it was discarded.");
        }

        progress?.Report(new PayloadProgress("Downloaded game-lib.jar", received, total));
    }

    private static string CacheDirectory(string version)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(Path.GetTempPath(), "RWML-Win");
        }

        var safe = string.Concat(version.Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        return Path.Combine(root, "RWML-Win", "payloads", safe);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Prefers the version read from the downloaded jar over the release tag.</summary>
    private static string JarVersionOfOrRelease(string jarPath, string releaseVersion)
    {
        var detected = JarVersion.Read(jarPath);
        return detected.Length > 0 ? detected : releaseVersion;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            ConnectTimeout = TimeSpan.FromSeconds(20),
        })
        {
            Timeout = TimeSpan.FromMinutes(30),
        };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("RWML-Win-Setup", AppInfo.SoftwareVersion));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    private static void TryDelete(string path)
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
            // A leftover download is replaced on the next attempt.
        }
    }

    private sealed record Asset(string Url, long Size);

    private sealed record Release(string Version, Asset? Jar, Asset? Sums);
}
