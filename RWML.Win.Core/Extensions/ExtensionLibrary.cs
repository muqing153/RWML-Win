using System.IO.Compression;
using System.Text.RegularExpressions;
using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>
/// Manages extension archives without executing extension code. All changes take effect in the
/// next game process, exactly like RWML's <c>DefaultExtensionLibrary</c>.
/// </summary>
public sealed partial class ExtensionLibrary
{
    public const long MaxArchiveBytes = 128L * 1024 * 1024;
    public const long MaxPackBytes = 512L * 1024 * 1024;
    public const string BuiltInId = "io.github.rwml.builtin";

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,159}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    private readonly string _directory;
    private readonly string _backupDirectory;
    private readonly ExtensionStateStore _state;
    private readonly Action<string>? _validate;
    private readonly object _gate = new();
    private bool _changed;
    private bool _versionSelectionRequired;

    public ExtensionLibrary(string extensionDirectory, string dataDirectory, Action<string>? validate = null)
    {
        _directory = Path.GetFullPath(extensionDirectory);
        _backupDirectory = _directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + "-backup";
        _state = ExtensionStateStore.Open(dataDirectory);
        _validate = validate;
    }

    public event EventHandler? Changed;

    public string Directory => _directory;

    public ExtensionStateStore State => _state;

    public bool RestartRequired
    {
        get
        {
            lock (_gate)
            {
                return _changed;
            }
        }
    }

    public bool VersionSelectionRequired
    {
        get
        {
            lock (_gate)
            {
                return _versionSelectionRequired;
            }
        }
    }

    public IReadOnlyList<ExtensionEntry> Entries()
    {
        lock (_gate)
        {
            return EntriesCore();
        }
    }


    public void SetEnabled(string id, bool enabled)
    {
        lock (_gate)
        {
            if (EntriesCore().All(entry => entry.Id != id))
            {
                throw new IOException("Unknown extension id: " + id);
            }

            if (_state.IsDisabled(id) != !enabled)
            {
                _state.SetDisabled(id, !enabled);
                MarkChanged();
            }
        }
    }

    public void SelectVersion(string archive)
    {
        lock (_gate)
        {
            var source = Path.GetFullPath(archive);
            var selected = EntriesCore()
                .FirstOrDefault(entry => entry.Valid && PathsEqual(entry.Source, source));
            if (selected is null)
            {
                throw new IOException("Unknown extension archive: " + archive);
            }

            var descriptor = ExtensionDescriptorReader.Read(source);
            var identity = ExtensionVersions.Identity(descriptor);
            if (identity != _state.SelectedVersions().GetValueOrDefault(descriptor.Id))
            {
                _state.SetSelectedVersion(descriptor.Id, identity);
                MarkChanged();
            }
        }
    }

    public void SelectResourcePack(string? id)
    {
        lock (_gate)
        {
            _state.SetSelectedResourcePack(id);
            MarkChanged();
        }
    }

    public string? SelectedResourcePack()
    {
        lock (_gate)
        {
            return _state.SelectedResourcePack();
        }
    }

    public ExtensionEntry ImportArchive(Stream input, bool replace)
    {
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(_directory);
            var temporary = Path.Combine(_directory, "import-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                Copy(input, temporary, MaxArchiveBytes);
                var entry = Install(temporary, replace, false);
                return entry ?? throw new IOException("The archive could not be installed");
            }
            finally
            {
                TryDelete(temporary);
                ExtensionDescriptorReader.Invalidate(temporary);
            }
        }
    }

    public ExtensionPackReport ImportPack(Stream input, bool replace)
    {
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(_directory);
            var temporary = Path.Combine(_directory, "pack-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                Copy(input, temporary, MaxPackBytes);
                var result = ExtensionPackImporter.ImportPack(temporary, _directory,
                    (jar, _) => Install(jar, replace, true));
                Apply(result.Manifest);
                return result.Report;
            }
            finally
            {
                TryDelete(temporary);
                ExtensionDescriptorReader.Invalidate(temporary);
            }
        }
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            var entry = Require(id);
            if (entry.BuiltIn)
            {
                throw new IOException("Built-in extensions cannot be removed");
            }

            RemoveArchive(entry.Source!);
        }
    }

    public void RemoveArchive(string archive)
    {
        lock (_gate)
        {
            var file = Managed(archive);
            if (!File.Exists(file)
                || !file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Not an extension archive: " + file);
            }

            File.Delete(file);
            ExtensionDescriptorReader.Invalidate(file);
            MarkChanged();
        }
    }

    private IReadOnlyList<ExtensionEntry> EntriesCore()
    {
        var descriptors = new List<ExtensionDescriptor> { BuiltInDescriptor() };
        var broken = new List<ExtensionEntry>();
        if (System.IO.Directory.Exists(_directory))
        {
            var archives = System.IO.Directory.EnumerateFiles(_directory)
                .Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();
            foreach (var archive in archives)
            {
                try
                {
                    descriptors.Add(ExtensionDescriptorReader.Read(archive));
                }
                catch (ExtensionException failure)
                {
                    var full = Path.GetFullPath(archive);
                    broken.Add(new ExtensionEntry(null, Path.GetFileName(archive), string.Empty, string.Empty,
                        Array.Empty<string>(), Array.Empty<string>(), full,
                        !PathsEqual(_directory, Path.GetDirectoryName(full)), false, false,
                        failure.Message));
                }
            }
        }

        var selectedVersions = _state.SelectedVersions();
        var versions = ExtensionVersions.Resolve(descriptors, selectedVersions);
        var selection = ExtensionSelection.Resolve(descriptors, _state.DisabledIds(), selectedVersions,
            _state.SelectedResourcePack());
        _versionSelectionRequired = ExtensionVersions.HasStaleSelection(descriptors, selectedVersions);

        var result = new List<ExtensionEntry>();
        foreach (var descriptor in descriptors)
        {
            selection.Excluded.TryGetValue(descriptor.Id, out var problem);
            var selected = versions.LoadOrder.Any(item => ReferenceEquals(item, descriptor));
            var incompatibility = RwmlVersion.Incompatibility(descriptor);
            var visibleProblem = incompatibility ?? (selected ? problem ?? string.Empty : string.Empty);
            var source = descriptor.Source;
            var builtIn = descriptor.IsBuiltIn
                || source is null
                || !PathsEqual(Path.GetDirectoryName(source), _directory);
            result.Add(new ExtensionEntry(descriptor.Id, descriptor.Name, descriptor.Version,
                descriptor.Description, descriptor.Authors, descriptor.DependsOn, source, builtIn,
                !_state.IsDisabled(descriptor.Id), false, visibleProblem, selected,
                versions.Excluded.ContainsKey(descriptor.Id)));
        }

        result.AddRange(broken);
        return result;
    }

    private ExtensionEntry? Install(string temporary, bool replace, bool tolerateExisting)
    {
        var descriptor = ExtensionDescriptorReader.Read(temporary);
        if (!IdPattern().IsMatch(descriptor.Id))
        {
            throw new IOException("Invalid extension id: " + descriptor.Id);
        }

        using (var zip = ZipFile.OpenRead(temporary))
        {
            var entryPoint = descriptor.MainClass.Replace('.', '/') + ".class";
            if (zip.GetEntry(entryPoint) is null)
            {
                throw new IOException("The entry point class is missing: " + descriptor.MainClass);
            }
        }

        _validate?.Invoke(temporary);

        var target = Path.Combine(_directory,
            "extension-" + descriptor.Id + "-" + descriptor.SourceSha256[..16] + ".jar");
        var staging = Path.GetFullPath(temporary);
        var matches = new List<ExtensionEntry>();
        foreach (var existing in EntriesCore())
        {
            if (PathsEqual(staging, existing.Source))
            {
                continue;
            }

            if (descriptor.Id == existing.Id)
            {
                matches.Add(existing);
            }
        }

        if (matches.Any(entry => entry.Source is null))
        {
            throw new IOException("Cannot replace a built-in extension: " + descriptor.Id);
        }

        ExtensionEntry? identical = null;
        foreach (var existing in matches)
        {
            var order = ExtensionVersion.Compare(descriptor.Version, existing.Version);
            if (order < 0 && !replace)
            {
                throw new IOException("A newer version of " + descriptor.Id
                    + " is already installed: " + existing.Version);
            }

            if (order != 0)
            {
                continue;
            }

            if (existing.BuiltIn && replace)
            {
                throw new IOException("Bundled archives cannot be replaced");
            }

            var old = ExtensionDescriptorReader.Read(existing.Source!);
            if (descriptor.SourceSha256 == old.SourceSha256)
            {
                identical = existing;
            }
            else if (!replace)
            {
                throw new IOException(descriptor.Id + " " + descriptor.Version + " already exists");
            }
            else if (existing.BuiltIn)
            {
                throw new IOException("Bundled archives cannot be replaced");
            }
        }

        var created = identical is null;
        if (identical is not null)
        {
            target = Path.GetFullPath(identical.Source!);
        }
        else
        {
            if (File.Exists(target))
            {
                throw new IOException("The destination is occupied by another archive: " + target);
            }

            File.Move(temporary, target);
            ExtensionDescriptorReader.Invalidate(target);
        }

        // Publish the new identity before retiring old files, so a failed state write never
        // strands the user without a working archive.
        var selectionChanged = false;
        try
        {
            var identity = ExtensionVersions.Identity(descriptor);
            if (matches.Count > 0 && identity != _state.SelectedVersions().GetValueOrDefault(descriptor.Id))
            {
                _state.SetSelectedVersion(descriptor.Id, identity);
                selectionChanged = true;
            }
        }
        catch (IOException)
        {
            if (created)
            {
                TryDelete(target);
            }

            throw;
        }

        var retired = false;
        foreach (var old in matches)
        {
            if (old.BuiltIn || old.Source is null)
            {
                continue;
            }

            var source = Managed(old.Source);
            if (PathsEqual(source, target))
            {
                continue;
            }

            try
            {
                System.IO.Directory.CreateDirectory(_backupDirectory);
                var destination = Path.Combine(_backupDirectory,
                    Path.GetFileName(source) + "." + Guid.NewGuid());
                File.Move(source, destination);
                retired = true;
            }
            catch (IOException)
            {
                // The selected identity still prevents duplicate loading; keep the archive and
                // let the next launch retire it instead of failing the whole import.
            }
        }

        if (created || selectionChanged || retired)
        {
            MarkChanged();
        }

        if (identical is not null && tolerateExisting)
        {
            return null;
        }

        foreach (var entry in EntriesCore())
        {
            if (PathsEqual(target, entry.Source))
            {
                return entry;
            }
        }

        throw new IOException("Imported archive is missing from the catalog: " + target);
    }

    private void Apply(ExtensionPackManifest manifest)
    {
        if (manifest.Pins.Count == 0 && manifest.Enabled.Count == 0 && manifest.Disabled.Count == 0)
        {
            return;
        }

        var current = EntriesCore();
        var touched = false;
        foreach (var pin in manifest.Pins)
        {
            var match = current.FirstOrDefault(entry =>
                pin.Key == entry.Id && pin.Value == entry.Version && entry.Source is not null);
            if (match is null)
            {
                continue;
            }

            var descriptor = ExtensionDescriptorReader.Read(match.Source!);
            _state.SetSelectedVersion(match.Id!, ExtensionVersions.Identity(descriptor));
            touched = true;
        }

        touched |= Toggle(current, manifest.Enabled, false);
        touched |= Toggle(current, manifest.Disabled, true);
        if (touched)
        {
            MarkChanged();
        }
    }

    private bool Toggle(IReadOnlyList<ExtensionEntry> current, IReadOnlyList<string> ids, bool disable)
    {
        var touched = false;
        foreach (var id in ids)
        {
            if (current.All(entry => entry.Id != id))
            {
                continue;
            }

            if (_state.IsDisabled(id) != disable)
            {
                _state.SetDisabled(id, disable);
                touched = true;
            }
        }

        return touched;
    }

    private string Managed(string file)
    {
        var normalized = Path.GetFullPath(file);
        var parent = Path.GetDirectoryName(normalized);
        if (PathsEqual(_directory, parent) && !IsSymbolicLink(normalized))
        {
            return normalized;
        }

        throw new IOException("Archive is outside the managed directories: " + file);
    }

    private ExtensionEntry Require(string id)
    {
        var matches = EntriesCore().Where(entry => entry.Id == id).ToList();
        if (matches.Count != 1)
        {
            throw new IOException("Unknown or duplicate extension id: " + id);
        }

        return matches[0];
    }

    private static ExtensionDescriptor BuiltInDescriptor() =>
        ExtensionDescriptor.BuiltIn(BuiltInId, "RWML Interface", RwmlVersion.Current,
            "Ships with RWML. Provides the launcher and game interface.",
            "io.github.rwml.builtin.BuiltinExtension", "io.github.rwml.builtin.VanillaInterface");

    private static bool PathsEqual(string? left, string? right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static string? Normalize(string? path)
    {
        if (path is null)
        {
            return null;
        }

        return Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool IsSymbolicLink(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static void Copy(Stream input, string target, long limit)
    {
        using var output = File.Create(target);
        var buffer = new byte[16384];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > limit)
            {
                throw new IOException("Archive exceeds " + limit / (1024 * 1024) + " MiB");
            }

            output.Write(buffer, 0, read);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    private void MarkChanged()
    {
        _changed = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
