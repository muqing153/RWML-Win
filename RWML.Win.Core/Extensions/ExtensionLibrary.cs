// ============================================================
// 文件：RWML.Win.Core/Extensions/ExtensionLibrary.cs
// 职责：管理扩展 JAR 归档的导入、替换、删除、启用与版本选择；只改动文件与状态，不执行扩展代码。
// ============================================================
using System.IO.Compression;
using System.Text.RegularExpressions;
using Rwml.Win.Core.Versions;

namespace Rwml.Win.Core.Extensions;

/// <summary>
/// 扩展归档管理入口：负责导入、替换、删除归档以及启用状态和版本选择。
/// 所有变更只落到文件与状态，不会加载或执行扩展代码，因此与 RWML 的 <c>DefaultExtensionLibrary</c> 一样，
/// 需等下一次游戏进程启动才真正生效。实例内部通过 <c>_gate</c> 串行化全部读写，可被 UI 与后台线程共享。
/// </summary>
public sealed partial class ExtensionLibrary
{
    /// <summary>单个扩展归档允许的最大字节数（128 MiB）。</summary>
    public const long MaxArchiveBytes = 128L * 1024 * 1024;

    /// <summary>扩展包 zip 允许的最大字节数（512 MiB）。</summary>
    public const long MaxPackBytes = 512L * 1024 * 1024;

    /// <summary>内置扩展（随游戏提供、没有源归档）的固定 ID。</summary>
    public const string BuiltInId = "io.github.rwml.builtin";

    /// <summary>扩展 ID 合法性校验：以字母或数字开头，仅含字母、数字、点、下划线和连字符。</summary>
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,159}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    /// <summary>受管理的扩展目录（绝对路径），只有此目录下的 <c>.jar</c> 才可被删除或替换。</summary>
    private readonly string _directory;

    /// <summary>旧归档的备份目录，命名规则为扩展目录追加 <c>-backup</c>。</summary>
    private readonly string _backupDirectory;

    /// <summary>启用状态与版本选择的持久化存储。</summary>
    private readonly ExtensionStateStore _state;

    /// <summary>可选的归档校验回调，安装前调用，通常用于外部安全检查。</summary>
    private readonly Action<string>? _validate;

    private readonly ExtensionDependencyResolver _dependencyResolver;

    /// <summary>保护所有状态与目录操作的互斥锁。</summary>
    private readonly object _gate = new();

    /// <summary>自上次启动以来是否发生过需要重启才能生效的变更。</summary>
    private bool _changed;

    /// <summary>是否存在指向已不存在归档的过期版本选择，需要用户重新确认。</summary>
    private bool _versionSelectionRequired;

    /// <summary>
    /// 创建扩展库并打开状态存储。
    /// </summary>
    /// <param name="extensionDirectory">扩展归档所在目录，不存在时在首次导入时按需创建。</param>
    /// <param name="dataDirectory">状态文件所在目录。</param>
    /// <param name="validate">可选的归档校验回调，在真正安装前对临时文件执行。</param>
    public ExtensionLibrary(string extensionDirectory, string dataDirectory, Action<string>? validate = null)
        : this(extensionDirectory, dataDirectory, validate, new ExtensionDependencyResolver())
    {
    }

    public ExtensionLibrary(string extensionDirectory, string dataDirectory, Action<string>? validate,
        ExtensionDependencyResolver dependencyResolver, ExtensionStateStore? state = null)
    {
        _directory = Path.GetFullPath(extensionDirectory);
        _backupDirectory = _directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + "-backup";
        _state = state ?? ExtensionStateStore.Open(dataDirectory);
        _validate = validate;
        _dependencyResolver = dependencyResolver;
    }

    /// <summary>当启用状态、版本选择或归档集合发生变更时触发。</summary>
    public event EventHandler? Changed;

    /// <summary>受管理的扩展目录绝对路径。</summary>
    public string Directory => _directory;

    /// <summary>底层状态存储，供需要读写禁用列表或版本选择的调用方使用。</summary>
    public ExtensionStateStore State => _state;

    /// <summary>是否需要重启游戏进程才能让当前变更生效。</summary>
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

    /// <summary>是否存在指向已消失归档的版本选择，需要 UI 提示用户重新选择。</summary>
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

    /// <summary>
    /// 枚举当前目录内的全部扩展（含内置扩展与无法解析的损坏归档），并计算选择/版本/兼容性结果。
    /// </summary>
    /// <returns>按目录顺序排列的扩展条目列表，损坏归档排在末尾。</returns>
    public IReadOnlyList<ExtensionEntry> Entries()
    {
        lock (_gate)
        {
            return EntriesCore();
        }
    }


    /// <summary>
    /// 启用或禁用一个已知扩展；仅当状态实际改变时才写入并标记需要重启。
    /// </summary>
    /// <param name="id">扩展 ID，必须已存在于当前目录。</param>
    /// <param name="enabled">true 表示启用，false 表示禁用。</param>
    /// <exception cref="IOException">ID 不存在时抛出。</exception>
    public void SetEnabled(string id, bool enabled)
    {
        lock (_gate)
        {
            if (EntriesCore().All(entry => entry.Id != id))
            {
                throw new IOException("Unknown extension id: " + id);
            }

            // 状态存储用 disabled 标记表示禁用，与 enabled 参数正好相反。
            if (_state.IsDisabled(id) != !enabled)
            {
                _state.SetDisabled(id, !enabled);
                MarkChanged();
            }
        }
    }

    /// <summary>
    /// 把某个具体归档设为该扩展 ID 的选中版本。
    /// </summary>
    /// <param name="archive">目标归档路径，必须对应当前有效条目。</param>
    /// <exception cref="IOException">归档未知或描述符无法读取时抛出。</exception>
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

            // 以描述符身份（SHA-256）而非常规版本号作为选中标识，避免同版本不同构建被混淆。
            var descriptor = ExtensionDescriptorReader.Read(source);
            var identity = ExtensionVersions.Identity(descriptor);
            if (identity != _state.SelectedVersions().GetValueOrDefault(descriptor.Id))
            {
                _state.SetSelectedVersion(descriptor.Id, identity);
                MarkChanged();
            }
        }
    }

    /// <summary>
    /// 设置首选的资源包 ID。
    /// </summary>
    /// <param name="id">资源包扩展 ID；传入 null 表示清除首选、由加载顺序自动决定。</param>
    public void SelectResourcePack(string? id)
    {
        lock (_gate)
        {
            _state.SetSelectedResourcePack(id);
            MarkChanged();
        }
    }

    /// <summary>
    /// 返回当前首选的资源包 ID，没有选择时返回 null。
    /// </summary>
    public string? SelectedResourcePack()
    {
        lock (_gate)
        {
            return _state.SelectedResourcePack();
        }
    }

    /// <summary>
    /// 从流导入单个扩展归档；内容先落到临时文件，校验通过后才进入受管理目录。
    /// </summary>
    /// <param name="input">归档数据流。</param>
    /// <param name="replace">是否允许覆盖同版本的已有归档。</param>
    /// <returns>安装后的扩展条目。</returns>
    /// <exception cref="IOException">归档过大、非法或已存在同名版本且不允许替换时抛出。</exception>
    public ExtensionEntry ImportArchive(Stream input, bool replace)
    {
        var result = TryImportArchive(input, replace);
        return result.Entry ?? throw new IOException(result.Conflict ?? "The archive could not be installed");
    }

    public (ExtensionEntry? Entry, string? Conflict) TryImportArchive(Stream input, bool replace)
    {
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(_directory);
            var temporary = Path.Combine(_directory, "import-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                Copy(input, temporary, MaxArchiveBytes);
                var entry = Install(temporary, replace, false, out var conflict);
                return (entry, conflict);
            }
            finally
            {
                TryDelete(temporary);
                ExtensionDescriptorReader.Invalidate(temporary);
            }
        }
    }

    /// <summary>
    /// 从 zip 扩展包导入多个归档，并应用包内清单声明的版本固定与启用/禁用状态。
    /// </summary>
    /// <param name="input">扩展包数据流。</param>
    /// <param name="replace">是否允许覆盖同版本已有归档。</param>
    /// <returns>逐个成员的成功、跳过与失败报告。</returns>
    public ExtensionPackReport ImportPack(Stream input, bool replace)
    {
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(_directory);
            var temporary = Path.Combine(_directory, "pack-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                Copy(input, temporary, MaxPackBytes);
                var result = ExtensionPackImporter.ImportMembers(temporary, _directory, (jar, _) =>
                {
                    var entry = Install(jar, replace, true, out var conflict);
                    return (entry, conflict);
                });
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

    /// <summary>
    /// 删除指定 ID 的扩展归档；内置扩展不可删除。
    /// </summary>
    /// <param name="id">扩展 ID，必须唯一匹配一个条目。</param>
    /// <exception cref="IOException">ID 未知、重复或属于内置扩展时抛出。</exception>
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

    /// <summary>
    /// 删除受管理目录内的一个 <c>.jar</c> 归档并失效其描述符缓存。
    /// </summary>
    /// <param name="archive">归档路径，必须位于受管理目录且不是符号链接。</param>
    /// <exception cref="IOException">路径越界、文件不存在或不是 JAR 时抛出。</exception>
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

    /// <summary>
    /// 扫描扩展目录、读取描述符，合并版本解析与选择结果后生成条目列表；调用方必须持有 <c>_gate</c>。
    /// </summary>
    private IReadOnlyList<ExtensionEntry> EntriesCore()
    {
        var descriptors = new List<ExtensionDescriptor> { BuiltInDescriptor() };
        var broken = new List<ExtensionEntry>();
        if (System.IO.Directory.Exists(_directory))
        {
            // 排序保证目录枚举顺序稳定，避免界面在不同机器上抖动。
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
                    // 损坏归档仍以“无效条目”呈现，便于用户看到文件名与失败原因。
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
            _state.SelectedResourcePack(), _dependencyResolver);
        _versionSelectionRequired = ExtensionVersions.HasStaleSelection(descriptors, selectedVersions);

        var result = new List<ExtensionEntry>();
        foreach (var descriptor in descriptors)
        {
            selection.Excluded.TryGetValue(descriptor.Id, out var problem);
            // 只有真正被选入加载顺序的候选才显示具体问题，其余重复候选保持静默。
            var selected = versions.LoadOrder.Any(item => ReferenceEquals(item, descriptor));
            var incompatibility = RwmlVersion.Incompatibility(descriptor);
            var visibleProblem = incompatibility ?? (selected ? problem ?? string.Empty : string.Empty);
            var source = descriptor.Source;
            // 没有源文件，或源文件不在受管理目录内，都按内置处理，避免误删外部文件。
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

    /// <summary>
    /// 安装一个临时归档：校验描述符与入口类、比对已有同 ID 归档、落盘并退休旧文件。
    /// 调用方必须持有 <c>_gate</c>。
    /// </summary>
    /// <param name="temporary">已写入临时文件的归档路径。</param>
    /// <param name="replace">是否允许覆盖同版本已有归档。</param>
    /// <param name="tolerateExisting">归档内容完全相同时是否静默返回 null。</param>
    /// <returns>安装后的条目；内容相同且允许容忍重复时返回 null。</returns>
    /// <param name="conflict">需要用户确认替换时的说明。</param>
    private ExtensionEntry? Install(string temporary, bool replace, bool tolerateExisting, out string? conflict)
    {
        conflict = null;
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
                conflict = "A newer version of " + descriptor.Id + " is already installed: " + existing.Version;
                return null;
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
                conflict = descriptor.Id + " " + descriptor.Version + " already exists";
                return null;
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

            File.SetLastWriteTimeUtc(temporary, DateTime.UtcNow);
            File.Move(temporary, target);
            ExtensionDescriptorReader.Invalidate(target);
        }

        // 先发布新身份再退休旧文件，这样即便状态写入失败也不会让用户失去可用归档。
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
                // 已有的选中身份仍会阻止重复加载；保留该归档并留到下次启动再退休，避免整体导入失败。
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

    /// <summary>
    /// 应用扩展包清单：固定指定版本、批量启用或禁用成员。
    /// 调用方必须持有 <c>_gate</c>。
    /// </summary>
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

    /// <summary>
    /// 按清单中的 ID 集合切换启用状态；ID 不存在时跳过。
    /// </summary>
    /// <returns>是否至少改动了一个扩展。</returns>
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

    /// <summary>
    /// 校验路径确实位于受管理目录内且不是符号链接，防止越界删除或替换。
    /// </summary>
    /// <param name="file">待校验的文件路径。</param>
    /// <returns>规范化后的绝对路径。</returns>
    /// <exception cref="IOException">路径越界或是符号链接时抛出。</exception>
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

    /// <summary>
    /// 要求给定 ID 恰好匹配一个扩展，否则视为未知或重复。
    /// </summary>
    private ExtensionEntry Require(string id)
    {
        var matches = EntriesCore().Where(entry => entry.Id == id).ToList();
        if (matches.Count != 1)
        {
            throw new IOException("Unknown or duplicate extension id: " + id);
        }

        return matches[0];
    }

    /// <summary>构造随游戏提供、没有源归档的内置界面扩展描述符。</summary>
    private static ExtensionDescriptor BuiltInDescriptor() =>
        ExtensionDescriptor.BuiltIn(BuiltInId, "RWML Interface", RwmlVersion.Current,
            "Ships with RWML. Provides the launcher and game interface.",
            "io.github.rwml.builtin.BuiltinExtension", "io.github.rwml.builtin.VanillaInterface");

    /// <summary>以忽略大小写的规范化全路径比较两个路径是否相同。</summary>
    private static bool PathsEqual(string? left, string? right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>把路径规范化为绝对路径并去掉结尾分隔符，便于稳定比较。</summary>
    private static string? Normalize(string? path)
    {
        if (path is null)
        {
            return null;
        }

        return Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>判断文件是否为符号链接（重解析点），文件不存在时返回 false。</summary>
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

    /// <summary>
    /// 把输入流复制到目标文件，同时流式校验总字节数不超过限制，防止超大归档撑爆磁盘。
    /// </summary>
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

    /// <summary>尽力删除临时文件，删除失败（例如仍被占用）时静默忽略。</summary>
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

    /// <summary>标记已发生需要重启的变更并通知订阅者；调用方必须持有 <c>_gate</c>。</summary>
    private void MarkChanged()
    {
        _changed = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
