using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Repository;

/// <summary>
/// Reads the extension catalog over HTTPS and installs archives. The security boundary lives
/// here: catalogs and archives must be credential-free HTTPS addresses, archives must carry a
/// SHA-256 digest verified before installation, and redirects are re-checked hop by hop.
/// </summary>
public sealed class RepositoryClient : IDisposable
{
    public const long MaxIndexBytes = 8L * 1024 * 1024;
    public const long MaxArtifactBytes = 256L * 1024 * 1024;
    public const int ConnectTimeoutMillis = 15_000;
    public const int IndexReadTimeoutMillis = 30_000;
    public const int ArchiveReadTimeoutMillis = 60_000;

    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);

    private readonly Uri _index;
    private readonly ExtensionLibrary _library;
    private readonly string _platform;
    private readonly RepositoryTransport _transport;
    private readonly string? _temporaryDirectory;
    private readonly string? _catalogCachePath;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _catalogGate = new(1, 1);

    private Catalog? _cached;
    private DateTimeOffset _cachedAt;

    public RepositoryClient(Uri index, ExtensionLibrary library, string platform = "jvm",
        string? temporaryDirectory = null, string? catalogCacheDirectory = null)
    {
        _index = RepositoryConfig.Validate(index.ToString());
        _library = library;
        _platform = NormalizePlatform(platform);
        _transport = new RepositoryTransport();
        _temporaryDirectory = temporaryDirectory;
        if (catalogCacheDirectory is not null)
        {
            var key = Hex(SHA256.HashData(Encoding.UTF8.GetBytes(_index.AbsoluteUri)));
            _catalogCachePath = Path.Combine(catalogCacheDirectory, key + ".json");
        }
    }

    public static RepositoryClient Open(ExtensionLibrary library, string dataDirectory) =>
        new(RepositoryConfig.Index(dataDirectory), library, "jvm",
            dataDirectory.Length == 0 ? null : Path.Combine(dataDirectory, "repository-tmp"),
            dataDirectory.Length == 0 ? null : Path.Combine(dataDirectory, "repository-cache"));

    public string Platform => _platform;

    public Uri Location => _index;

    public ExtensionLibrary Library => _library;

    public async Task<Catalog?> ReadCachedCatalogAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_cached is not null)
            {
                return _cached;
            }
        }

        if (_catalogCachePath is null)
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(_catalogCachePath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, bufferSize: 4096, useAsync: true);
            var length = stream.Length;
            if (length > MaxIndexBytes)
            {
                return null;
            }

            var bytes = new byte[(int)length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            var catalog = CatalogParser.Parse(Encoding.UTF8.GetString(bytes), _index);
            lock (_gate)
            {
                return _cached ?? catalog;
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<Catalog> CatalogAsync(CancellationToken cancellationToken = default) =>
        await LoadAsync(false, cancellationToken).ConfigureAwait(false);

    public async Task<Catalog> BrowseCatalogAsync(Catalog installationCatalog,
        CancellationToken cancellationToken = default)
    {
        if (_index != new Uri(RepositoryConfig.DefaultIndex))
        {
            return installationCatalog;
        }

        var source = new Uri(RepositoryConfig.OfficialSearch);
        var document = await ReadIndexAsync(source, cancellationToken).ConfigureAwait(false);
        return CatalogParser.Parse(Encoding.UTF8.GetString(document), source);
    }

    public async Task<Catalog> RefreshAsync(CancellationToken cancellationToken = default) =>
        await LoadAsync(true, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<CatalogEntry>> SearchAsync(string? query,
        CancellationToken cancellationToken = default)
    {
        var catalog = await CatalogAsync(cancellationToken).ConfigureAwait(false);
        var tokens = Tokens(query);
        if (tokens.Count == 0)
        {
            return catalog.Entries;
        }

        var matches = new List<(CatalogEntry Entry, int Score)>();
        foreach (var entry in catalog.Entries)
        {
            var score = Score(entry, tokens);
            if (score > 0)
            {
                matches.Add((entry, score));
            }
        }

        return matches
            .OrderByDescending(match => match.Score)
            .ThenBy(match => match.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .Select(match => match.Entry)
            .ToArray();
    }

    public async Task<IReadOnlyList<AvailableUpdate>> UpdatesAsync(
        IReadOnlyList<ExtensionEntry> installed, CancellationToken cancellationToken = default)
    {
        var catalog = await CatalogAsync(cancellationToken).ConfigureAwait(false);
        return AvailableUpdates(catalog.Entries, installed, _platform);
    }

    public static IReadOnlyList<AvailableUpdate> AvailableUpdates(
        IEnumerable<CatalogEntry> entries, IEnumerable<ExtensionEntry> installed, string platform)
    {
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in installed)
        {
            if (entry?.Id is null || entry.BuiltIn || !entry.Valid || entry.Version is null)
            {
                continue;
            }

            if (!versions.TryGetValue(entry.Id, out var current)
                || ExtensionVersion.Compare(entry.Version, current) > 0)
            {
                versions[entry.Id] = entry.Version;
            }
        }

        var result = new List<AvailableUpdate>();
        foreach (var entry in entries)
        {
            if (!entry.Supports(platform))
            {
                continue;
            }

            var artifacts = entry.ArtifactsFor(platform);
            if (artifacts.Count == 0 || artifacts.Any(artifact => !artifact.Usable()))
            {
                continue;
            }

            foreach (var artifact in artifacts)
            {
                var target = artifact.Version;
                if (target.Length == 0 && artifact.Id == entry.Id)
                {
                    target = entry.Version;
                }

                if (versions.TryGetValue(artifact.Id, out var current)
                    && target.Length > 0 && ExtensionVersion.Compare(target, current) > 0)
                {
                    result.Add(new AvailableUpdate(entry.Id,
                        versions.GetValueOrDefault(entry.Id, current), entry));
                    break;
                }
            }
        }

        result.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));
        return result;
    }

    public Task<InstallReport> InstallAsync(string id, TransferProgress? progress = null,
        CancellationToken cancellationToken = default) =>
        InstallAsync(id, _platform, progress, cancellationToken);

    public async Task<InstallReport> InstallAsync(string id, string targetPlatform,
        TransferProgress? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new RepositoryException("No extension id was given to install");
        }

        var target = NormalizePlatform(string.IsNullOrWhiteSpace(targetPlatform) ? _platform : targetPlatform);
        var catalog = await CatalogAsync(cancellationToken).ConfigureAwait(false);
        var entry = catalog.Find(id)
            ?? throw new RepositoryException("The repository has no entry for " + id);
        return await InstallEntryAsync(entry, target, progress ?? TransferProgressExtensions.Noop,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<InstallReport> InstallPreviewAsync(string id, string version,
        TransferProgress? progress = null, CancellationToken cancellationToken = default)
    {
        var catalog = await CatalogAsync(cancellationToken).ConfigureAwait(false);
        var entry = catalog.FindPreview(id);
        if (entry is null || entry.Version != version)
        {
            throw new RepositoryException(
                "The selected preview is no longer available. Refresh the repository and select it again.");
        }

        return await InstallEntryAsync(entry, _platform, progress ?? TransferProgressExtensions.Noop,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<Catalog> LoadAsync(bool refresh, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!refresh && _cached is not null && DateTimeOffset.UtcNow - _cachedAt < CacheDuration)
            {
                return _cached;
            }
        }

        await _catalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (!refresh && _cached is not null && DateTimeOffset.UtcNow - _cachedAt < CacheDuration)
                {
                    return _cached;
                }
            }

            var document = await ReadIndexAsync(_index, cancellationToken).ConfigureAwait(false);
            var catalog = CatalogParser.Parse(Encoding.UTF8.GetString(document), _index);
            await SaveCatalogCacheAsync(document, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _cached = catalog;
                _cachedAt = DateTimeOffset.UtcNow;
            }

            return catalog;
        }
        finally
        {
            _catalogGate.Release();
        }
    }

    private async Task SaveCatalogCacheAsync(byte[] document, CancellationToken cancellationToken)
    {
        if (_catalogCachePath is null)
        {
            return;
        }

        var temporary = _catalogCachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_catalogCachePath)!);
            await File.WriteAllBytesAsync(temporary, document, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, _catalogCachePath, overwrite: true);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not save the repository catalog cache: {0}", failure.Message);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private async Task<byte[]> ReadIndexAsync(Uri source, CancellationToken cancellationToken)
    {
        using var response = await _transport.GetAsync(source, "application/json",
            IndexReadTimeoutMillis, cancellationToken).ConfigureAwait(false);
        RepositoryConfig.RequireHttps(response.Uri, "The repository");
        if (response.Status != 200)
        {
            throw new RepositoryException("The extension repository returned HTTP " + response.Status);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        long total = 0;
        while (true)
        {
            var count = await RepositoryTransport.ReadAsync(response.Body, chunk,
                IndexReadTimeoutMillis, cancellationToken).ConfigureAwait(false);
            if (count <= 0)
            {
                break;
            }

            total += count;
            if (total > MaxIndexBytes)
            {
                throw new RepositoryException("The extension repository document exceeds 8 MiB");
            }

            buffer.Write(chunk, 0, count);
        }

        return buffer.ToArray();
    }

    private async Task<InstallReport> InstallEntryAsync(CatalogEntry entry, string target,
        TransferProgress progress, CancellationToken cancellationToken)
    {
        if (!entry.Supports(target))
        {
            throw new RepositoryException(entry.Name + " " + entry.Version + " does not support " + target);
        }

        var artifacts = entry.ArtifactsFor(target);
        if (artifacts.Count == 0)
        {
            throw new RepositoryException(entry.Name + " " + entry.Version + " has no " + target + " archive");
        }

        foreach (var artifact in artifacts)
        {
            if (!artifact.Usable())
            {
                throw new RepositoryException("The " + target + " archive of " + entry.Name
                    + " has no SHA-256 digest; RWML refuses to install unverified code");
            }
        }

        var selected = new List<(ExtensionArtifact Artifact, IReadOnlyList<ExtensionPart> Parts)>();
        long total = 0;
        foreach (var artifact in artifacts)
        {
            var parts = SplitExtensionArchive.Select(artifact.Parts, SplitExtensionArchive.System(target));
            selected.Add((artifact, parts));
            total += Math.Max(artifact.Size, 0L);
            total += parts.Sum(part => part.Size);
        }

        var imported = new List<ExtensionEntry>();
        var skipped = new List<string>();
        var failed = new Dictionary<string, string>(StringComparer.Ordinal);
        long downloaded = 0;
        var staged = new List<(ExtensionArtifact Artifact, string Archive)>();
        var activeCaches = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var (artifact, parts) in selected)
            {
                var archive = await DownloadAsync(artifact, downloaded, total, progress,
                    cancellationToken).ConfigureAwait(false);
                staged.Add((artifact, archive));
                downloaded += Math.Max(artifact.Size, 0L);
                if (parts.Count > 0)
                {
                    var merged = await AssembleAsync(artifact, archive, target, parts, downloaded,
                        total, progress, activeCaches, cancellationToken).ConfigureAwait(false);
                    ReplaceStaged(staged, artifact, merged);
                    downloaded += parts.Sum(part => part.Size);
                }
            }

            foreach (var (artifact, archive) in staged)
            {
                try
                {
                    await using var input = File.OpenRead(archive);
                    var installed = _library.ImportArchive(input, true);
                    if (installed is null)
                    {
                        failed[artifact.Url] = "The archive could not be installed";
                    }
                    else if (installed.Valid)
                    {
                        imported.Add(installed);
                    }
                    else
                    {
                        skipped.Add(artifact.Id + ": " + installed.Problem);
                    }
                }
                catch (IOException failure)
                {
                    failed[artifact.Id] = failure.Message;
                    break;
                }
            }

            if (failed.Count == 0 && skipped.Count == 0)
            {
                PruneCaches(activeCaches);
            }
        }
        finally
        {
            foreach (var (_, archive) in staged)
            {
                TryDelete(archive);
            }
        }

        return new InstallReport(entry.Id, entry.Version, imported, skipped, failed);
    }

    private async Task<string> AssembleAsync(ExtensionArtifact artifact, string main, string target,
        IReadOnlyList<ExtensionPart> parts, long downloaded, long total, TransferProgress progress,
        Dictionary<string, HashSet<string>> activeCaches, CancellationToken cancellationToken)
    {
        var inputs = new List<string> { main };
        var temporary = new List<string>();
        var cache = _temporaryDirectory is null ? null
            : Path.Combine(Path.GetDirectoryName(_temporaryDirectory)!,
                "repository-parts", Hex(Sha256(Encoding.UTF8.GetBytes(artifact.Id))));
        HashSet<string>? retained = null;
        if (cache is not null)
        {
            if (!activeCaches.TryGetValue(cache, out retained))
            {
                retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                activeCaches[cache] = retained;
            }

            Directory.CreateDirectory(cache);
        }

        var assembled = TemporaryArchive();
        var ready = false;
        try
        {
            foreach (var part in parts)
            {
                string? member = null;
                if (cache is not null)
                {
                    member = Path.Combine(cache,
                        Hex(Sha256(Encoding.UTF8.GetBytes(
                            part.Name + "\n" + part.Version + "\n" + part.Target + "\n"
                            + part.Sha256.ToLowerInvariant()))) + ".zip");
                }

                if (member is null || !MatchesPart(member, part))
                {
                    var fetched = await DownloadAsync(
                        new ExtensionArtifact(part.Name, target, part.Url, part.Sha256, part.Size),
                        downloaded, total, progress, cancellationToken)
                        .ConfigureAwait(false);
                    temporary.Add(fetched);
                    if (member is null)
                    {
                        member = fetched;
                    }
                    else
                    {
                        Directory.CreateDirectory(cache!);
                        File.Move(fetched, member, overwrite: true);
                    }
                }
                else
                {
                    progress(downloaded + part.Size, total, "Verified cached " + part.Name);
                }

                downloaded += part.Size;
                inputs.Add(member);
                retained?.Add(member);
            }

            SplitExtensionArchive.Join(inputs, assembled, target == "android");
            if (new FileInfo(assembled).Length > MaxArtifactBytes)
            {
                throw new RepositoryException("Assembled extension exceeds the archive size limit");
            }

            try
            {
                var descriptor = ExtensionDescriptorReader.Read(assembled);
                if (artifact.Id != descriptor.Id)
                {
                    throw new RepositoryException("Unexpected extension ID");
                }
            }
            catch (ExtensionException invalid)
            {
                throw new RepositoryException("Invalid assembled extension archive", invalid);
            }

            ready = true;
            return assembled;
        }
        finally
        {
            foreach (var path in temporary)
            {
                TryDelete(path);
            }

            if (!ready)
            {
                TryDelete(assembled);
            }
        }
    }

    private async Task<string> DownloadAsync(ExtensionArtifact artifact, long alreadyDownloaded,
        long total, TransferProgress progress, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(artifact.Url, UriKind.Absolute, out var uri))
        {
            throw new RepositoryException("The archive address is invalid: " + artifact.Url);
        }

        RepositoryConfig.RequireHttps(uri, "The archive");
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new RepositoryException(
                "The archive address must not contain credentials: " + artifact.Url);
        }

        if (artifact.Size > MaxArtifactBytes)
        {
            throw new RepositoryException("The archive of " + artifact.Id + " exceeds 256 MiB");
        }

        using var response = await _transport.GetAsync(uri, "application/octet-stream",
            ArchiveReadTimeoutMillis, cancellationToken).ConfigureAwait(false);
        RepositoryConfig.RequireHttps(response.Uri, "The archive");
        if (response.Status != 200)
        {
            throw new RepositoryException("Downloading " + artifact.Url + " returned HTTP "
                + response.Status);
        }

        if (response.ContentLength > MaxArtifactBytes)
        {
            throw new RepositoryException("The archive of " + artifact.Id + " exceeds 256 MiB");
        }

        var target = TemporaryArchive();
        try
        {
            await using var output = File.Create(target);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[32 * 1024];
            long received = 0;
            var clock = Stopwatch.StartNew();
            var lastReport = TimeSpan.Zero;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = await RepositoryTransport.ReadAsync(response.Body, buffer,
                    ArchiveReadTimeoutMillis, cancellationToken).ConfigureAwait(false);
                if (count <= 0)
                {
                    break;
                }

                received += count;
                if (received > MaxArtifactBytes || (artifact.Size > 0 && received > artifact.Size))
                {
                    throw new RepositoryException("The archive of " + artifact.Id
                        + " is larger than the repository declared");
                }

                await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken)
                    .ConfigureAwait(false);
                digest.AppendData(buffer, 0, count);
                if (clock.Elapsed - lastReport >= TimeSpan.FromMilliseconds(100))
                {
                    lastReport = clock.Elapsed;
                    progress(alreadyDownloaded + received, total, "Downloading " + artifact.Id);
                }
            }

            if (artifact.Size > 0 && received != artifact.Size)
            {
                throw new RepositoryException("The archive of " + artifact.Id + " has " + received
                    + " bytes, but the repository declared " + artifact.Size);
            }

            var actual = Hex(digest.GetHashAndReset());
            if (!actual.Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new RepositoryException("The archive of " + artifact.Id
                    + " failed SHA-256 verification; the download was discarded");
            }

            progress(alreadyDownloaded + received, total, "Downloaded " + artifact.Id);
            return target;
        }
        catch
        {
            TryDelete(target);
            throw;
        }
    }

    private static bool MatchesPart(string path, ExtensionPart part)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != part.Size)
        {
            return false;
        }

        using var stream = File.OpenRead(path);
        return Hex(SHA256.HashData(stream)).Equals(part.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private void PruneCaches(Dictionary<string, HashSet<string>> activeCaches)
    {
        foreach (var cache in activeCaches)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(cache.Key))
                {
                    var name = Path.GetFileName(file);
                    if (!cache.Value.Contains(file)
                        && name.Length == 68 && name.EndsWith(".zip", StringComparison.Ordinal)
                        && name[..64].All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
                    {
                        TryDelete(file);
                    }
                }
            }
            catch (IOException)
            {
            }
        }
    }

    private string TemporaryArchive()
    {
        var directory = _temporaryDirectory;
        if (string.IsNullOrEmpty(directory))
        {
            directory = Path.GetTempPath();
        }

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory,
            "rwml-repository-" + Guid.NewGuid().ToString("N") + ".part");
        File.Create(path).Dispose();
        return path;
    }

    private static void ReplaceStaged(List<(ExtensionArtifact Artifact, string Archive)> staged,
        ExtensionArtifact artifact, string archive)
    {
        var index = staged.FindIndex(item => ReferenceEquals(item.Artifact, artifact));
        if (index < 0)
        {
            return;
        }

        var previous = staged[index].Archive;
        staged[index] = (artifact, archive);
        if (!string.Equals(previous, archive, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(previous);
        }
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    private static string NormalizePlatform(string? platform)
    {
        var value = (platform ?? string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            "android" => "android",
            "jvm" or "desktop" or "" => "jvm",
            _ => throw new ArgumentException("Unsupported platform: " + platform),
        };
    }

    private static List<string> Tokens(string? query)
    {
        var tokens = new List<string>();
        if (query is null)
        {
            return tokens;
        }

        foreach (var token in query.Trim().ToLowerInvariant()
                     .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!tokens.Contains(token))
            {
                tokens.Add(token);
            }
        }

        return tokens;
    }

    internal static int Score(CatalogEntry entry, IReadOnlyList<string> tokens)
    {
        var id = entry.Id.ToLowerInvariant();
        var name = entry.Name.ToLowerInvariant();
        var summary = entry.Summary.ToLowerInvariant();
        var description = entry.Description.ToLowerInvariant();
        var keywords = entry.Keywords();
        var total = 0;
        foreach (var token in tokens)
        {
            var best = 0;
            if (id == token)
            {
                best = 120;
            }
            else if (id.StartsWith(token, StringComparison.Ordinal))
            {
                best = 90;
            }
            else if (id.Contains(token, StringComparison.Ordinal))
            {
                best = 70;
            }

            if (name == token)
            {
                best = Math.Max(best, 110);
            }
            else if (name.StartsWith(token, StringComparison.Ordinal))
            {
                best = Math.Max(best, 85);
            }
            else if (name.Contains(token, StringComparison.Ordinal))
            {
                best = Math.Max(best, 65);
            }

            if (keywords.Contains(token))
            {
                best = Math.Max(best, 45);
            }

            if (summary.Contains(token, StringComparison.Ordinal))
            {
                best = Math.Max(best, 25);
            }

            if (description.Contains(token, StringComparison.Ordinal))
            {
                best = Math.Max(best, 10);
            }

            if (best == 0)
            {
                return 0;
            }

            total += best;
        }

        return total;
    }

    private static byte[] Sha256(byte[] data) => SHA256.HashData(data);

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    public void Dispose() => _transport.Dispose();
}
