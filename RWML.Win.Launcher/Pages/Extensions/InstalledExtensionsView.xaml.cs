using Rwml.Win.Launcher.Localization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

using Microsoft.Win32;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages.Extensions;

public partial class InstalledExtensionsView : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private readonly ExtensionLibrary _library;
    private readonly bool _global;
    private readonly bool _reference;
    private readonly bool _allowImport;
    internal event EventHandler? ArchivesChanged;
    private readonly ObservableCollection<ExtensionItem> _installed = new();
    private string _installedQuery = string.Empty;
    private int _refreshRequested;
    private bool _refreshRunning;
    private InstalledSnapshot? _snapshot;

    internal InstalledExtensionsView(LauncherSession session, MainWindow window,
        ExtensionLibrary library, bool global = false, bool reference = false, bool allowImport = false)
    {
        _session = session;
        _window = window;
        _library = library;
        _global = global;
        _reference = reference;
        _allowImport = allowImport;
        InitializeComponent();
        InstalledList.ItemsSource = _installed;

        if (reference)
        {
            SourceFolderPanel.Visibility = Visibility.Visible;
            SourceFolderPath.Text = library.Directory;
            SourceFolderPath.ToolTip = library.Directory;
        }
        if (global)
        {
            OpenExtensionsButton.Visibility = Visibility.Collapsed;
            RefreshButton.Visibility = Visibility.Collapsed;
        }
        if (reference && !allowImport) ImportButton.Visibility = Visibility.Collapsed;
    }

    internal void RefreshInstalled()
    {
        // Reading descriptors hashes whole archives (one JVM package here is ~95 MiB), so parsing
        // runs on a worker thread. Requests are coalesced: a newer request discards the older
        // snapshot instead of queueing one rebuild after another.
        _refreshRequested++;
        if (!_refreshRunning)
        {
            _ = DrainRefreshesAsync();
        }
    }

    private async Task DrainRefreshesAsync()
    {
        _refreshRunning = true;
        try
        {
            while (true)
            {
                var requested = _refreshRequested;
                InstalledSnapshot snapshot;
                try
                {
                    snapshot = await Task.Run(BuildSnapshot);
                }
                catch (Exception failure)
                {
                    _session.Log("Could not refresh extensions: " + failure.Message);
                    return;
                }

                if (requested != _refreshRequested)
                {
                    continue;
                }

                ApplySnapshot(snapshot);
                if (_refreshRequested == requested)
                {
                    return;
                }
            }
        }
        finally
        {
            _refreshRunning = false;
        }
    }

    private InstalledSnapshot BuildSnapshot()
    {
        IReadOnlyList<ExtensionEntry> entries = [];
        IReadOnlyList<ExtensionArchiveInfo> archives = [];
        var sourceStatus = string.Empty;
        try
        {
            if (_reference)
            {
                var folder = _library.Directory;
                if (!Directory.EnumerateFiles(folder, "*.jar").Any())
                {
                    sourceStatus = Strings.ExtensionsSourceNoArchives;
                    var child = Path.Combine(folder, "extensions");
                    try
                    {
                        if (Directory.Exists(child) && Directory.EnumerateFiles(child, "*.jar").Any())
                            sourceStatus += " " + string.Format(Strings.ExtensionsSourceNestedArchives, child);
                    }
                    catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                    {
                        _session.Log("Could not inspect extension subfolder: " + failure.Message);
                    }
                }
            }

            entries = _library.Entries();
            archives = VersionGroup.Scan(_library.Directory);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _session.Log("Could not read extensions: " + failure.Message);
            if (_reference)
                sourceStatus = string.Format(Strings.CustomExtensionsReadFailed, _library.Directory, failure.Message);
        }

        var counts = archives
            .Where(item => item.Id is not null)
            .GroupBy(item => item.Id!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        IReadOnlyDictionary<string, ExtensionNote> notes;
        try
        {
            notes = ExtensionNotes.Read();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _session.Log("Could not read extension notes: " + failure.Message);
            notes = new Dictionary<string, ExtensionNote>();
        }

        var importedTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.Source is not { } path) continue;
            try
            {
                var archive = new FileInfo(path);
                if (archive.Exists) importedTimes[path] = archive.LastWriteTime;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                _session.Log("Could not read extension timestamp: " + failure.Message);
            }
        }
        return new InstalledSnapshot(entries, counts, notes, importedTimes, sourceStatus);
    }

    private void ApplySnapshot(InstalledSnapshot snapshot)
    {
        _snapshot = snapshot;
        SourceFolderStatus.Text = snapshot.SourceStatus;
        SourceFolderStatus.Visibility = snapshot.SourceStatus.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderInstalled();
        UpdateInstalledNotice();
    }

    /// <summary>Filters the cached snapshot in memory, so typing in the search box is immediate.</summary>
    private void RenderInstalled()
    {
        if (_snapshot is null)
        {
            return;
        }

        _installed.Clear();
        var rows = _snapshot.Entries.Where(entry => !_global || entry.Source is not null)
            .Select(entry =>
            {
                var count = entry.Id is not null && _snapshot.Counts.TryGetValue(entry.Id, out var value)
                    ? value : 1;
                _snapshot.Notes.TryGetValue(ExtensionNotes.Key(_library.Directory, entry), out var note);
                DateTime? imported = entry.Source is not null && _snapshot.ImportedTimes.TryGetValue(entry.Source, out var time)
                    ? time : null;
                return new ExtensionItem(entry, count, _global, _reference, note, imported);
            });
        foreach (var row in rows.Where(MatchesInstalled)
                     .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(row => row.Version, StringComparer.OrdinalIgnoreCase))
            _installed.Add(row);

        InstalledEmptyText.Visibility = _installed.Count == 0 && _snapshot.SourceStatus.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private bool MatchesInstalled(ExtensionItem item) =>
        _installedQuery.Length == 0
        || Contains(item.Name, _installedQuery)
        || Contains(item.Id, _installedQuery)
        || Contains(item.Description, _installedQuery)
        || Contains(item.OriginalName, _installedQuery)
        || Contains(item.OriginalDescription, _installedQuery);

    private async void EditNoteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: ExtensionItem item }) return;

        var name = new Wpf.Ui.Controls.TextBox
        {
            Text = item.Note?.Name ?? string.Empty,
            PlaceholderText = item.OriginalName,
        };
        var description = new Wpf.Ui.Controls.TextBox
        {
            Text = item.Note?.Description ?? string.Empty,
            PlaceholderText = item.OriginalDescription,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 92,
            MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var fields = new StackPanel { Width = 300 };
        fields.Children.Add(new Label { Content = Strings.ExtensionsNoteName, Target = name });
        fields.Children.Add(name);
        fields.Children.Add(new Label { Content = Strings.ExtensionsNoteDescription, Target = description });
        fields.Children.Add(description);

        try
        {
            var dialog = new Wpf.Ui.Controls.ContentDialog
            {
                Title = Strings.ExtensionsEditNote,
                Content = fields,
                PrimaryButtonText = Strings.CommonConfirm,
                CloseButtonText = Strings.CommonCancel,
            };
            if (await FluentDialogs.ShowAsync(_window, dialog) != Wpf.Ui.Controls.ContentDialogResult.Primary) return;

            var key = ExtensionNotes.Key(_library.Directory, item.Entry);
            var note = new ExtensionNote(name.Text.Trim(), description.Text.Trim());
            var notes = await Task.Run(() => ExtensionNotes.Save(key, note));
            if (_snapshot is not null)
            {
                _snapshot = _snapshot with { Notes = notes };
                RenderInstalled();
            }
            if (_refreshRunning) RefreshInstalled();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowError(failure.Message);
        }
    }

    private void UpdateInstalledNotice()
    {
        // The page subtitle already says changes take effect on the next launch, so the separate
        // "restart RWML to apply changes" banner is redundant. Only a required version choice,
        // which offers an action, still shows a notice.
        if (!_global && _library.VersionSelectionRequired)
        {
            InstalledNotice.Visibility = Visibility.Visible;
            InstalledNoticeText.Text = Strings.ExtensionsChooseVersionRequired;
            ChooseVersionButton.Visibility = Visibility.Visible;
        }
        else
        {
            InstalledNotice.Visibility = Visibility.Collapsed;
            ChooseVersionButton.Visibility = Visibility.Collapsed;
        }
    }

    private void InstalledSearchChanged(object sender, TextChangedEventArgs e)
    {
        // Filtering the cached snapshot is cheap, so there is no debounce timer and no reparse:
        // every keystroke updates the list immediately.
        _installedQuery = InstalledSearch.Text.Trim();
        RenderInstalled();
    }

    private void ToggleClick(object sender, RoutedEventArgs e)
    {
        // Enabling or disabling an extension only persists a flag, so it stays available while
        // the repository catalog or an archive download is in progress.
        if (_global || !_session.HasRwmlEngine || sender is not CheckBox { Tag: ExtensionItem item } box || !item.Entry.Valid
            || item.Entry.Id is null)
        {
            return;
        }

        var enabled = box.IsChecked == true;
        if (enabled == item.Enabled)
        {
            return;
        }

        try
        {
            _library.SetEnabled(item.Entry.Id, enabled);
            _session.Log((enabled ? "Enabled " : "Disabled ") + item.Entry.Id);

            // Update the row in place instead of rebuilding the collection. RefreshInstalled()
            // clears the ItemsControl, which would destroy this very checkbox while its Click
            // handler still runs (UI Automation reported ElementNotEnabled and clicks could be
            // lost). SyncInstalled() then folds in cross-extension effects such as conflicts.
            item.ApplyEnabled(enabled);
            SyncInstalled();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The click already flipped the visual state; pull it back from the source because
            // nothing was persisted. UpdateTarget keeps the binding attached, unlike assigning
            // IsChecked directly (which would replace the binding with a local value).
            box.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
            ShowError(failure.Message);
        }

        UpdateInstalledNotice();
    }

    /// <summary>
    /// Re-reads the catalog after a toggle and updates the already materialized rows in place,
    /// preserving the clicked checkbox, keyboard focus and the scroll offset.
    /// </summary>
    private void SyncInstalled()
    {
        IReadOnlyList<ExtensionEntry> entries;
        try
        {
            entries = _library.Entries();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _session.Log("Could not refresh extensions: " + failure.Message);
            return;
        }

        if (_snapshot is not null)
        {
            _snapshot = _snapshot with { Entries = entries };
        }

        var bySource = entries
            .Where(entry => entry.Source is not null)
            .GroupBy(entry => entry.Source!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var item in _installed)
        {
            if (item.Entry.Source is not null
                && bySource.TryGetValue(item.Entry.Source, out var latest))
            {
                item.RefreshFrom(latest);
            }
        }
    }

    private async void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (_reference || (!_global && (_window.GameActive || LocalDirectoryChanged())) || sender is not Button { Tag: ExtensionItem item }
            || string.IsNullOrEmpty(item.Entry.Source))
        {
            return;
        }

        if (!await FluentDialogs.ConfirmAsync(_window, Strings.ExtensionsRemove,
                string.Format(Strings.ExtensionsRemoveConfirm, item.Name),
                Strings.CommonYes, Strings.CommonNo, danger: true))
        {
            return;
        }

        try
        {
            if (!_global && !_session.HasRwmlEngine)
            {
                ShowError(Strings.RwmlEngineRequiredForExtensions);
                return;
            }

            if (_global && !GlobalExtensionInstall.CanWrite())
                await GlobalExtensionInstall.RunArchiveElevatedAsync("remove", Path.GetFileName(item.Entry.Source));
            else
                _library.RemoveArchive(item.Entry.Source);
            ArchivesChanged?.Invoke(this, EventArgs.Empty);
            _session.Log("Removed " + item.Entry.Source);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            ShowError(failure.Message);
        }

        RefreshInstalled();
    }

    private async void ChooseVersionClick(object sender, RoutedEventArgs e)
    {
        if (!_global && !_session.HasRwmlEngine) return;
        var button = sender as Button;
        var target = (button?.Tag as ExtensionItem)?.Entry.Id;
        await ResolveVersionsAsync(target);
    }

    private async Task ResolveVersionsAsync(string? id)
    {
        var archives = VersionGroup.Scan(_library.Directory);
        var groups = VersionGroup.FromArchives(archives,
            _library.State.SelectedVersions());
        if (id is not null)
        {
            groups = groups.Where(group => group.Id == id).ToArray();
        }

        if (groups.Count == 0)
        {
            _ = _library.Entries();
            if (_library.VersionSelectionRequired)
            {
                ShowError(Strings.NoInstalledArchiveCanSatisfyThe);
            }

            return;
        }

        var dialog = new VersionDialog(groups);
        if (!await dialog.ShowForWindowAsync(_window))
        {
            return;
        }

        try
        {
            foreach (var archive in dialog.SelectedArchives)
            {
                _library.SelectVersion(archive);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
        }

        RefreshInstalled();
    }

    private async void ImportClick(object sender, RoutedEventArgs e)
    {

        var dialog = new OpenFileDialog
        {
            Title = Strings.ExtensionsImport,
            Filter = Strings.ExtensionsArchiveFilter + "|*.jar;*.zip|"
                     + Strings.ExtensionsJarFilter + "|*.jar",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(_window) != true)
        {
            return;
        }

        await ImportFilesAsync([dialog.FileName]);
    }

    internal bool IsImporting { get; private set; }

    internal async Task ImportFilesAsync(string[] paths)
    {
        if (IsImporting || (_reference && !_allowImport)) return;
        if (!_global && !_session.HasRwmlEngine)
        {
            ShowError(Strings.RwmlEngineRequiredForExtensions);
            return;
        }

        if (!_global && (_window.GameActive || LocalDirectoryChanged()))
        {
            ShowError(Strings.ExitTheGameBeforeSwitchingFolders);
            return;
        }

        IsImporting = true;
        ImportButton.IsEnabled = false;
        try
        {
            InstalledSearch.Clear();
            foreach (var path in paths)
            {
                await ImportFileAsync(path, replace: false);
            }
        }
        finally
        {
            IsImporting = false;
            ImportButton.IsEnabled = true;
            ArchivesChanged?.Invoke(this, EventArgs.Empty);
            RefreshInstalled();
        }
    }

    private bool LocalDirectoryChanged() => !_reference && _session.HasGame
        && !Rwml.Win.Core.Config.LauncherSettings.SameDirectory(_library.Directory,
            Rwml.Win.Core.Launch.GameExtensionScope.LocalDirectory(_session.GameDirectory));

    private async Task ImportFileAsync(string path, bool replace)
    {
        try
        {
            if (_global && !GlobalExtensionInstall.CanWrite())
            {
                await GlobalExtensionInstall.RunArchiveElevatedAsync(replace ? "replace" : "import", path);
                return;
            }

            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                ExtensionPackReport report;
                using (var stream = File.OpenRead(path))
                {
                    report = await Task.Run(() => _library.ImportPack(stream, replace));
                }

                _session.Log("Imported pack " + Path.GetFileName(path) + ": "
                             + report.Installed + " installed, " + report.Skipped.Count + " skipped, "
                             + report.Failed.Count + " failed.");
                if (!replace && report.Failed.Values.Any(GlobalExtensionInstall.LooksLikeArchiveConflict))
                {
                    await ConfirmArchiveReplacementAsync(path);
                    return;
                }

                var summary = string.Format(Strings.ExtensionsPackSummary, report.Installed, report.Skipped.Count, report.Failed.Count);
                if (report.Failed.Count > 0)
                {
                    summary += Environment.NewLine + Strings.ExtensionsPackFailed + ": "
                               + string.Join("; ", report.Failed.Values);
                }

                FluentDialogs.ShowInfo(_window, Strings.ExtensionsPackTitle, summary,
                    Strings.CommonClose);
            }
            else
            {
                (ExtensionEntry? Entry, string? Conflict) result;
                using (var stream = File.OpenRead(path))
                {
                    result = await Task.Run(() => _library.TryImportArchive(stream, replace));
                }

                if (result.Conflict is not null)
                {
                    await ConfirmArchiveReplacementAsync(path);
                    return;
                }

                var entry = result.Entry!;
                _session.Log("Imported " + entry.Id + " " + entry.Version + " from "
                             + Path.GetFileName(path));
            }
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException
            or UnauthorizedAccessException or ExtensionException or OperationCanceledException
            or System.ComponentModel.Win32Exception)
        {
            if (!replace && GlobalExtensionInstall.LooksLikeArchiveConflict(failure.Message))
            {
                await ConfirmArchiveReplacementAsync(path);
                return;
            }

            ShowError(Path.GetFileName(path) + Environment.NewLine + failure.Message);
        }
    }

    private async Task ConfirmArchiveReplacementAsync(string path)
    {
        var prompt = Path.GetFileName(path) + Environment.NewLine + Strings.ExtensionsReplaceConfirm;
        if (await FluentDialogs.ConfirmAsync(_window, Strings.ExtensionsReplace,
            prompt, Strings.CommonYes, Strings.CommonNo))
        {
            await ImportFileAsync(path, replace: true);
        }
    }

    private void RefreshClick(object sender, RoutedEventArgs e)
    {
        RefreshInstalled();
    }

    private void OpenExtensionsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!_reference) Directory.CreateDirectory(_library.Directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _library.Directory,
                UseShellExecute = true,
            });
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private static bool Contains(string? value, string query) =>
        value is not null && value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void ShowError(string message) =>
        FluentDialogs.ShowInfo(_window, Strings.CommonError, message, Strings.CommonClose);

    private sealed record InstalledSnapshot(
        IReadOnlyList<ExtensionEntry> Entries,
        IReadOnlyDictionary<string, int> Counts,
        IReadOnlyDictionary<string, ExtensionNote> Notes,
        IReadOnlyDictionary<string, DateTime> ImportedTimes,
        string SourceStatus);
}
