// ============================================================
// 文件：RWML.Win.Core/Extensions/ExtensionStateStore.cs
// 职责：持久化扩展的启用/禁用状态、选中的归档标识与资源包选择，格式与 RWML 保持互通。
// ============================================================
using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Extensions;

/// <summary>
/// Persists per-extension enablement and selected archive identities. File format and keys
/// match RWML's <c>ExtensionStateStore</c> so both hosts can share the same data directory.
/// </summary>
public sealed class ExtensionStateStore
{
    private const string FileName = "extension-state.properties";
    private const string DisabledKey = "disabled";
    private const string ResourcePackKey = "resourcePack";

    private readonly string _file;
    private readonly Dictionary<string, string> _disabledArchives = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _selectedVersions = new(StringComparer.Ordinal);
    private readonly List<string> _disabled = new();
    private readonly object _gate = new();
    private string? _resourcePack;

    private ExtensionStateStore(string file)
    {
        _file = file;
    }

    public static ExtensionStateStore Open(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        var store = new ExtensionStateStore(Path.Combine(dataDirectory, FileName));
        store.Read();
        return store;
    }

    public bool IsDisabled(string id)
    {
        lock (_gate)
        {
            return _disabled.Contains(id);
        }
    }

    public IReadOnlyList<string> DisabledIds()
    {
        lock (_gate)
        {
            return _disabled.ToArray();
        }
    }

    public void SetDisabled(string id, bool disable)
    {
        lock (_gate)
        {
            var changed = disable ? AddUnique(_disabled, id) : _disabled.Remove(id);
            if (!changed)
            {
                return;
            }

            try
            {
                Write();
            }
            catch
            {
                if (disable)
                {
                    _disabled.Remove(id);
                }
                else
                {
                    _disabled.Add(id);
                }

                throw;
            }
        }
    }

    public IReadOnlyDictionary<string, string> SelectedVersions()
    {
        lock (_gate)
        {
            return new Dictionary<string, string>(_selectedVersions, StringComparer.Ordinal);
        }
    }

    public string? SelectedResourcePack()
    {
        lock (_gate)
        {
            return _resourcePack;
        }
    }

    public void SetSelectedResourcePack(string? id)
    {
        lock (_gate)
        {
            var previous = _resourcePack;
            if (string.Equals(previous, id, StringComparison.Ordinal))
            {
                return;
            }

            _resourcePack = id;
            try
            {
                Write();
            }
            catch
            {
                _resourcePack = previous;
                throw;
            }
        }
    }

    public void SetSelectedVersion(string id, string? identity)
    {
        lock (_gate)
        {
            _selectedVersions.TryGetValue(id, out var previous);
            if (string.Equals(previous, identity, StringComparison.Ordinal))
            {
                return;
            }

            if (identity is null)
            {
                _selectedVersions.Remove(id);
            }
            else
            {
                _selectedVersions[id] = identity;
            }

            try
            {
                Write();
            }
            catch
            {
                if (previous is null)
                {
                    _selectedVersions.Remove(id);
                }
                else
                {
                    _selectedVersions[id] = previous;
                }

                throw;
            }
        }
    }

    public bool IsArchiveDisabled(string archive)
    {
        lock (_gate)
        {
            return _disabledArchives.Count > 0 && _disabledArchives.ContainsKey(ArchiveIdentity(archive));
        }
    }

    public void QuarantineArchive(string archive, string reason)
    {
        lock (_gate)
        {
            var identity = ArchiveIdentity(archive);
            _disabledArchives.TryGetValue(identity, out var previous);
            _disabledArchives[identity] = reason;
            try
            {
                Write();
            }
            catch
            {
                if (previous is null)
                {
                    _disabledArchives.Remove(identity);
                }
                else
                {
                    _disabledArchives[identity] = previous;
                }

                throw;
            }
        }
    }

    private static string ArchiveIdentity(string archive)
    {
        using var stream = File.OpenRead(archive);
        return ExtensionDescriptorReader.Sha256(stream);
    }

    private void Read()
    {
        if (!File.Exists(_file))
        {
            return;
        }

        JavaProperties properties;
        try
        {
            properties = JavaProperties.LoadFile(_file);
        }
        catch (Exception)
        {
            return;
        }

        foreach (var key in properties.Names)
        {
            if (key.StartsWith("disabledArchive.", StringComparison.Ordinal))
            {
                _disabledArchives[key["disabledArchive.".Length..]] = properties.Get(key) ?? string.Empty;
            }
            else if (key.StartsWith("selected.", StringComparison.Ordinal))
            {
                _selectedVersions[key["selected.".Length..]] = properties.Get(key) ?? string.Empty;
            }
        }

        var raw = properties.Get(DisabledKey, string.Empty);
        foreach (var part in raw.Split(new[] { ',', ';', ' ', '\t', '\r', '\n', '\f' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var id = part.Trim();
            if (id.Length > 0 && !_disabled.Contains(id))
            {
                _disabled.Add(id);
            }
        }

        var pack = properties.Get(ResourcePackKey, string.Empty).Trim();
        _resourcePack = pack.Length == 0 ? null : pack;
    }

    private void Write()
    {
        var properties = new JavaProperties();
        properties.Set(DisabledKey, string.Join(",", _disabled));
        if (!string.IsNullOrWhiteSpace(_resourcePack))
        {
            properties.Set(ResourcePackKey, _resourcePack);
        }

        foreach (var pair in _selectedVersions)
        {
            properties.Set("selected." + pair.Key, pair.Value);
        }

        foreach (var pair in _disabledArchives)
        {
            properties.Set("disabledArchive." + pair.Key, pair.Value);
        }

        properties.Save(_file, "Persisted extension state and selected archive identities");
    }

    private static bool AddUnique(List<string> values, string value)
    {
        if (values.Contains(value))
        {
            return false;
        }

        values.Add(value);
        return true;
    }
}
