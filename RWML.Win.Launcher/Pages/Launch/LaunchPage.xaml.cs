using Rwml.Win.Launcher.Localization;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Launch;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;
using InfoBar = Wpf.Ui.Controls.InfoBar;
using InfoBarSeverity = Wpf.Ui.Controls.InfoBarSeverity;

namespace Rwml.Win.Launcher.Pages.Launch;

public partial class LaunchPage : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private ExtensionLoadHistory? _history;
    private Task? _initialLoad;
    private int _refreshRevision;
    private bool _changingExtensionSource;
    private readonly string? _rwxDirectory;
    private readonly LaunchLibraryPage _owner;
    private bool _updatingExtensionSource;
    private bool _changingEngine;
    private readonly System.Windows.Threading.DispatcherTimer _logTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _busy;
    private bool _changingSteamEntry;
    private SteamLaunchOptionsState _steamOptionsState;
    internal bool IsActive => _busy || _changingSteamEntry || _changingEngine || _changingExtensionSource;
    internal bool CanRemove => !IsActive;
    internal string GameDirectory => _rwxDirectory ?? _session.GameDirectory;
    internal bool IsRwx => _rwxDirectory is not null;
    private bool _finishedSteamLaunch;
    private string _displayedJavaPath = string.Empty;
    internal bool IsRunning { get; private set; }
    private ILaunchMonitor? _activeLaunch;
    private bool _cancelled;
    private bool _forceCloseRequested;
    private CancellationTokenSource? _preparation;

    public LaunchPage(LauncherSession session, MainWindow window, LaunchLibraryPage owner, string? rwxDirectory = null)
    {
        _session = session;
        _window = window;
        _owner = owner;
        _rwxDirectory = rwxDirectory;
        InitializeComponent();
        GameExpander.ContextMenu = owner.CreateGameMenu(GameDirectory);
        Loaded += OnLoaded;
        if (IsRwx)
        {
            HeaderGamePath.Text = GameDirectory;
            RwxGameTypeLabel.Visibility = Visibility.Visible;
            RwxDetails.Visibility = Visibility.Visible;
            BadgePanel.Visibility = Visibility.Collapsed;
            OpenDataFolderButton.IsEnabled = false;
            OpenLogButton.IsEnabled = false;
            EngineCard.IsEnabled = false;
            ExtensionSourceCard.IsEnabled = false;
            JavaCard.IsEnabled = false;
            JvmCard.IsEnabled = false;

        }
        else
        {
            _logTimer.Tick += (_, _) =>
            {
                if (LogExpander.IsExpanded && _activeLaunch is not null && LaunchLog.SelectionLength == 0)
                    UpdateLog(_activeLaunch.RecentLog);
            };
            ApplyLabels();
            HeaderGamePath.Text = _session.GameDirectory;
        }

        IsEnabled = false;
        StartHint.Text = Strings.LauncherLoading;
    }

    private async Task LoadGameDetailsAsync()
    {
        if (IsRwx)
        {
            var version = await Task.Run(() => LaunchLibraryPage.ReadRwxVersion(GameDirectory));
            HeaderGameVersion.Text = string.IsNullOrWhiteSpace(version) ? Strings.GameVersionUnknown
                : string.Format(Strings.GameVersionLabel, version);
            UpdateStartAvailability();
            IsEnabled = true;
            return;
        }

        var details = await Task.Run(() =>
        {
            var settings = LauncherSettings.Load();
            var game = settings.FindGame(_session.GameDirectory);
            var home = FindDisplayedJava(game, settings);
            var history = new ExtensionLoadHistory(_session.DataDirectory, _session.Log);
            JvmSettings? jvm = null;
            try { jvm = JvmSettings.Load(Path.Combine(_session.DataDirectory, JvmSettings.FileName)); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                _session.Log("Could not read JVM options: " + failure.Message);
            }
            return (Game: game, Home: home, History: history, Jvm: jvm);
        });
        _history = details.History;
        DisplayExtensionSource(details.Game);
        DisplayGameJava(details.Game, details.Home);
        if (details.Jvm is { } jvm)
        {
            MaxHeapBox.Text = jvm.MaximumHeap == 0 ? string.Empty : jvm.MaximumHeap.ToString();
            InitialHeapBox.Text = jvm.InitialHeap == 0 ? string.Empty : jvm.InitialHeap.ToString();
            StackBox.Text = jvm.ThreadStack == 0 ? string.Empty : jvm.ThreadStack.ToString();
        }
        await RefreshAllAsync(refreshInheritedJava: false);
        IsEnabled = true;
    }

    internal void Expand() => GameExpander.IsExpanded = true;

    internal void SetGameHeader(string name, bool isDefault)
    {
        GameTitle.Text = name;
        DefaultLabel.Visibility = isDefault ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DisplayExtensionSource(GameProfile? game)
    {
        _updatingExtensionSource = true;
        var custom = !string.IsNullOrWhiteSpace(game?.CustomExtensionDirectory);
        ExtensionSourceBox.SelectedIndex = custom ? 2 : game?.UseGlobalExtensions == true ? 1 : 0;
        CustomExtensionsPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        CustomExtensionsPath.Text = game?.CustomExtensionDirectory ?? string.Empty;
        _updatingExtensionSource = false;
    }

    private async void ExtensionSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingExtensionSource || ExtensionSourceBox.SelectedIndex < 0 || !_session.HasRwmlEngine) return;
        await ChangeExtensionSourceAsync(ExtensionSourceBox.SelectedIndex);
    }

    private async void BrowseExtensionsClick(object sender, RoutedEventArgs e) =>
        await ChangeExtensionSourceAsync(2);

    private async Task ChangeExtensionSourceAsync(int source)
    {
        if (IsActive) return;
        var game = LauncherSettings.Load().FindGame(_session.GameDirectory);
        DisplayExtensionSource(game);
        if (game is null) return;
        _changingExtensionSource = true;
        _owner.UpdateStartAvailability();
        try
        {
            string? custom = null;
            if (source == 2)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Strings.CustomExtensionDirectory };
                if (game.CustomExtensionDirectory is { } previous) dialog.InitialDirectory = previous;
                if (dialog.ShowDialog(_window) != true) return;
                custom = Path.TrimEndingDirectorySeparator(dialog.FolderName);
                try { await Task.Run(() => LaunchService.VerifyExtensionDirectoryReadable(custom)); }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    ShowError(string.Format(Strings.CustomExtensionsReadFailed, custom, failure.Message));
                    return;
                }
            }

            // Other settings may have changed while the folder picker or the read check was open.
            var settings = LauncherSettings.Load();
            game = settings.FindGame(_session.GameDirectory);
            if (game is null) return;
            var updated = game with { UseGlobalExtensions = source == 1, CustomExtensionDirectory = custom };
            settings.Games[settings.Games.IndexOf(game)] = updated;
            settings.Save();
            DisplayExtensionSource(updated);
            await RefreshAllAsync();
            _window.RefreshExtensionSections();
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
        finally
        {
            _changingExtensionSource = false;
            _owner.UpdateStartAvailability();
        }
    }

    private static string? FindDisplayedJava(GameProfile? game, LauncherSettings settings) =>
        game?.JavaHome ?? settings.GlobalJavaHome
        ?? JavaRuntime.BestSystemHome() ?? JavaRuntime.CachedHome() ?? JavaRuntime.BestSystemHome(required: 1);

    private void DisplayGameJava(GameProfile? game) =>
        DisplayGameJava(game, FindDisplayedJava(game, LauncherSettings.Load()));

    private void DisplayGameJava(GameProfile? game, string? home)
    {
        UseGlobalJava.IsChecked = game?.JavaHome is null;
        GameJavaPath.IsReadOnly = UseGlobalJava.IsChecked == true;
        BrowseGameJavaButton.IsEnabled = !GameJavaPath.IsReadOnly;
        _displayedJavaPath = home ?? string.Empty;
        GameJavaPath.Text = _displayedJavaPath;
        GameJavaInfo.IsOpen = false;
    }

    private void UseGlobalJavaClick(object sender, RoutedEventArgs e)
    {
        var useGlobal = UseGlobalJava.IsChecked == true;
        GameJavaPath.IsReadOnly = useGlobal;
        BrowseGameJavaButton.IsEnabled = !useGlobal;
        SaveGameJava(useGlobal);
    }

    private void GameJavaPathLostFocus(object sender, RoutedEventArgs e)
    {
        if (!GameJavaPath.IsReadOnly && GameJavaPath.Text != _displayedJavaPath)
            SaveGameJava(false);
    }

    private void BrowseGameJavaClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Strings.CustomJavaPath };
        if (Directory.Exists(GameJavaPath.Text)) dialog.InitialDirectory = GameJavaPath.Text;
        if (dialog.ShowDialog(_window) != true) return;
        GameJavaPath.Text = dialog.FolderName;
        SaveGameJava(false);
    }

    private void SaveGameJava(bool useGlobal)
    {
        try
        {
            var settings = LauncherSettings.Load();
            var game = settings.FindGame(_session.GameDirectory);
            if (game is null) return;
            if (!useGlobal && string.IsNullOrWhiteSpace(GameJavaPath.Text))
                throw new ArgumentException(Strings.Java25Missing);
            var home = useGlobal ? null : JavaRuntime.NormalizeHome(GameJavaPath.Text);
            if (home is not null && JavaRuntime.VersionOf(home) < JavaRuntime.RequiredFeatureVersion)
                throw new ArgumentException(Strings.Java25Missing);

            var updated = game with { JavaHome = home };
            if (updated != game)
            {
                settings.Games[settings.Games.IndexOf(game)] = updated;
                settings.Save();
            }
            DisplayGameJava(updated);
            RefreshAll();
        }
        catch (Exception failure)
        {
            ShowCardInfo(GameJavaInfo, InfoBarSeverity.Error, failure.Message);
            if (useGlobal)
            {
                GameJavaPath.IsReadOnly = false;
                BrowseGameJavaButton.IsEnabled = true;
                UseGlobalJava.IsChecked = false;
            }
        }
    }

    private void ChangeGameJarClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || IsActive) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var latest = new MenuItem { Header = Strings.InstallLatestGameJar };
        var local = new MenuItem { Header = Strings.ChooseLocalGameJar };
        latest.Click += async (_, _) => await InstallGameJarAsync(null);
        local.Click += async (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JAR (*.jar)|*.jar" };
            if (dialog.ShowDialog(_window) == true) await InstallGameJarAsync(dialog.FileName);
        };
        menu.Items.Add(latest);
        menu.Items.Add(local);
        button.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private Task InstallGameJarAsync(string? file) => ChangeEngineAsync(async () =>
    {
        var payload = file is null
            ? await GamePayloadSource.DownloadAsync(null)
            : await Task.Run(() => GamePayloadSource.UseLocal(file));
        var result = await Task.Run(() => GameInstaller.Install(_session.GameDirectory, payload, null, _session.Log));
        return string.Format(Strings.GameJarInstalled, result.Version);
    });

    private async void RemoveEngineClick(object sender, RoutedEventArgs e)
    {
        if (IsActive || !_session.HasRwmlEngine) return;
        if (!await FluentDialogs.ConfirmAsync(_window, Strings.RemoveRwmlEngine, Strings.RemoveRwmlEngineConfirm,
            Strings.RemoveRwmlEngine, Strings.CommonCancel, danger: true))
            return;

        await ChangeEngineAsync(async () =>
        {
            await Task.Run(() => GameInstaller.RestoreOriginalEngine(_session.GameDirectory, _session.Log));
            return Strings.RwmlEngineRemoved;
        });
    }

    private async Task ChangeEngineAsync(Func<Task<string>> change)
    {
        if (IsActive) return;
        _changingEngine = true;
        _owner.UpdateStartAvailability();
        ShowCardInfo(EngineInfo, InfoBarSeverity.Informational, Strings.GameJarWorking);
        try
        {
            var message = await change();
            _session.ActivateEngineVersion();
            ShowCardInfo(EngineInfo, InfoBarSeverity.Success, message);
        }
        catch (Exception failure)
        {
            ShowCardInfo(EngineInfo, InfoBarSeverity.Error, failure.Message);
        }
        finally
        {
            _changingEngine = false;
            RefreshAll();
            _owner.UpdateStartAvailability();
            _window.RefreshExtensionSections();
        }
    }

    private static void ShowCardInfo(InfoBar info, InfoBarSeverity severity, string message)
    {
        info.Severity = severity;
        info.Message = message;
        info.IsOpen = true;
    }

    private void ApplyLabels()
    {
        CopyLogButton.Content = Strings.CopyAll;
        StartButton.Content = Strings.LauncherStart;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        AlignExpanderChevronToTop();
        if (_initialLoad is null)
        {
            await (_initialLoad = LoadGameDetailsAsync());
        }
        else if (!IsRwx && !IsActive)
        {
            await _initialLoad;
            RefreshAll();
        }
    }

    /// <summary>
    /// CardExpander 模板内箭头默认垂直居中于整个 Header，Header 较高时箭头会落到内容中部；
    /// 此处将其改为顶部对齐，使其与标题行对齐。
    /// </summary>
    private void AlignExpanderChevronToTop()
    {
        if (GameExpander.Template?.FindName("ExpanderToggleButton", GameExpander)
            is not System.Windows.Controls.Primitives.ToggleButton toggle)
            return;
        if (toggle.Template?.FindName("ChevronGrid", toggle) is not Grid chevron)
            return;
        chevron.VerticalAlignment = VerticalAlignment.Top;
        chevron.Margin = new Thickness(0, 2, 0, 0);
    }

    private void GameExpanded(object sender, RoutedEventArgs e)
    {
        if (!IsRwx && ReferenceEquals(e.OriginalSource, GameExpander) && IsLoaded && IsEnabled && !IsActive)
        {
            RefreshAll();
        }
    }

    internal void UpdateStartAvailability()
    {
        if (IsRwx)
        {
            var installed = LaunchLibraryPage.IsRwxDirectory(GameDirectory);
            var running = _owner.IsRwxRunning(GameDirectory);
            StartButton.IsEnabled = installed && !running;
            StartButton.Content = running ? Strings.GameRunning : Strings.LauncherStart;
            StartHint.Text = installed ? string.Empty : Strings.RwxMissingExecutable;
            return;
        }

        ApplyStartAvailability(_session.HasGameExecutable, _session.HasRwmlEngine, HasEngineBackup());
    }

    private bool HasEngineBackup() => File.Exists(Path.Combine(GameDirectory, GameInstaller.BackupName));

    private void ApplyStartAvailability(bool hasExecutable, bool hasEngine, bool hasBackup)
    {
        var available = !IsActive;
        if (!_busy)
            StartButton.IsEnabled = available && hasExecutable;
        ExtensionSourceBox.IsEnabled = BrowseExtensionsButton.IsEnabled = available && hasEngine;
        InstallEngineButton.IsEnabled = available;
        RemoveEngineButton.IsEnabled = available && hasEngine && hasBackup;
        RemoveEngineButton.ToolTip = hasEngine && !hasBackup ? Strings.RwmlEngineBackupMissing : null;
        SteamEntrySwitch.IsEnabled = available && !_session.SessionMode;
    }

    private async void RefreshAll() => await RefreshAllAsync();

    private async Task RefreshAllAsync(bool refreshInheritedJava = true)
    {
        var revision = ++_refreshRevision;
        var history = _history!;
        var useInheritedJava = refreshInheritedJava && UseGlobalJava.IsChecked == true;
        var details = await Task.Run(() =>
        {
            var settings = LauncherSettings.Load();
            var game = settings.FindGame(GameDirectory);
            var client = GameLocator.SteamClientForGame(GameDirectory);
            var steamState = client is not null ? ReadSteamOptions(client) : SteamLaunchOptionsState.Unavailable;
            var java = _session.FindJavaHome();
            var hasEngine = _session.HasRwmlEngine;
            var hasExecutable = _session.HasGameExecutable;
            var library = _session.LibraryFor(game);
            string? extensionError = null;
            IReadOnlyList<ExtensionEntry> entries = [];
            if (hasEngine)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(game?.CustomExtensionDirectory))
                        LaunchService.VerifyExtensionDirectoryReadable(library.Directory);
                    entries = library.Entries();
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    _session.Log("Could not read extensions: " + failure.Message);
                    if (!string.IsNullOrWhiteSpace(game?.CustomExtensionDirectory))
                        extensionError = string.Format(Strings.CustomExtensionsReadFailed, library.Directory, failure.Message);
                }
            }

            var badges = ReadBadges(entries, java, library, history, hasExecutable);
            return (Game: game, InheritedJava: useInheritedJava ? FindDisplayedJava(game, settings) : null,
                HasSteam: client is not null, SteamState: steamState, Version: GameVersion.Read(GameDirectory),
                HasEngine: hasEngine, EngineVersion: hasEngine ? _session.InstalledVersion : string.Empty,
                HasExecutable: hasExecutable, HasBackup: HasEngineBackup(), NeedsVersion: library.VersionSelectionRequired,
                ExtensionError: extensionError, Badges: badges);
        });

        if (revision != _refreshRevision || _busy) return;
        SteamEntryCard.Visibility = details.HasSteam ? Visibility.Visible : Visibility.Collapsed;
        _steamOptionsState = details.SteamState;
        SteamEntrySwitch.IsChecked = _steamOptionsState is SteamLaunchOptionsState.Configured
            or SteamLaunchOptionsState.DifferentRwmlCommand;
        if (useInheritedJava && UseGlobalJava.IsChecked == true)
            DisplayGameJava(details.Game, details.InheritedJava);
        RenderBadges(details.Badges);
        HeaderGameVersion.Text = details.Version is null ? Strings.GameVersionUnknown
            : string.Format(Strings.GameVersionLabel, details.Version);

        var hasEngine = details.HasEngine;
        EngineStatus.Text = hasEngine
            ? string.Format(Strings.RwmlEngineInstalledVersion, details.EngineVersion is { Length: > 0 } engineVersion
                ? engineVersion : JarVersion.Unknown)
            : Strings.NotInstalled;
        if (!hasEngine)
        {
            NoticeBorder.Visibility = Visibility.Visible;
            NoticeText.Text = Strings.RwmlEngineRequiredForExtensions;
            ChooseVersionButton.Visibility = Visibility.Collapsed;
        }
        else if (details.ExtensionError is { } error)
        {
            NoticeBorder.Visibility = Visibility.Visible;
            NoticeText.Text = error;
            ChooseVersionButton.Visibility = Visibility.Collapsed;
        }
        else if (details.NeedsVersion)
        {
            NoticeBorder.Visibility = Visibility.Visible;
            NoticeText.Text = Strings.ExtensionsChooseVersionRequired;
            ChooseVersionButton.Visibility = Visibility.Visible;
        }
        else
        {
            NoticeBorder.Visibility = Visibility.Collapsed;
        }

        StartHint.Text = details.HasExecutable ? string.Empty : Strings.RustedWarfare64ExeIsMissing;
        ApplyStartAvailability(details.HasExecutable, hasEngine, details.HasBackup);
    }

    private sealed record BadgeDetails(bool HasExecutable, int? JavaVersion, LoadState Outcome,
        (ExtensionEntry Entry, LoadState State)[] Extensions);

    private BadgeDetails ReadBadges(IReadOnlyList<ExtensionEntry> entries, string? java,
        ExtensionLibrary library, ExtensionLoadHistory history, bool hasExecutable)
    {
        var snapshot = entries.Select(entry => (entry, ExtensionLoadHistory.Key(entry))).ToArray();
        var outcome = history.ResultFor(ConfigurationKey(snapshot, library));
        return new BadgeDetails(hasExecutable, java is null ? null : JavaRuntime.VersionOf(java),
            outcome, entries.Select(entry => (entry, history.State(entry))).ToArray());
    }

    private void RefreshBadges(IReadOnlyList<ExtensionEntry> entries, string? java) =>
        RenderBadges(ReadBadges(entries, java, _session.ActiveLibrary, _history!, _session.HasGameExecutable));

    private void RenderBadges(BadgeDetails badges)
    {
        BadgePanel.Children.Clear();
        AddBadge(Strings.GameFilesVerified,
            badges.HasExecutable ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush");
        AddBadge(badges.JavaVersion is int version ? "Java " + version : Strings.Java25Missing,
            badges.JavaVersion is not null ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");

        var enabled = badges.Extensions.Count(item => ExtensionLoadHistory.Enabled(item.Entry));
        var badge = AddBadge($"{badges.Extensions.Length}/{enabled}" + Strings.EnabledCountSuffix, StatusBrush(badges.Outcome));
        if (badges.Extensions.Length > 0)
        {
            var details = new StackPanel();
            var statuses = badges.Extensions;
            foreach (var (entry, status) in statuses.OrderByDescending(item => item.State))
            {
                var label = status switch
                {
                    LoadState.Failed => Strings.Failed,
                    LoadState.Passed => Strings.Passed,
                    _ => ExtensionLoadHistory.Enabled(entry) ? Strings.Pending : Strings.Disabled,
                };
                var name = entry.FileName.Length == 0 ? entry.Name : entry.FileName;
                var row = new TextBlock
                {
                    Text = $"{label}  {name}",
                    MaxWidth = 480,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 2),
                };
                if (StatusBrush(status) is string brush) row.SetResourceReference(TextBlock.ForegroundProperty, brush);
                details.Children.Add(row);
            }
            badge.ToolTip = details;
        }

        if (SteamEntryCard.Visibility == Visibility.Visible)
        {
            var status = _steamOptionsState switch
            {
                SteamLaunchOptionsState.Configured => Strings.SteamEntryInstalled,
                SteamLaunchOptionsState.Removed => Strings.LauncherIsNotTheGameEntry,
                SteamLaunchOptionsState.DifferentRwmlCommand => Strings.SteamLaunchOptionsMismatch,
                _ => Strings.SteamLaunchOptionsUnknown,
            };
            AddBadge(status, _steamOptionsState == SteamLaunchOptionsState.Configured
                ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
        }
    }

    private SteamLaunchOptionsState ReadSteamOptions(string client)
    {
        try
        {
            return SteamLaunchOptions.Read(client, SteamEntry.LaunchOptions(_session.GameDirectory));
        }
        catch (InvalidOperationException)
        {
            return SteamLaunchOptionsState.Unavailable;
        }
    }

    private async void SteamEntryClick(object sender, RoutedEventArgs e)
    {
        if (IsActive || _session.SessionMode) return;

        var enable = SteamEntrySwitch.IsChecked == true;
        _changingSteamEntry = true;
        _owner.UpdateStartAvailability();
        try
        {
            var directory = _session.GameDirectory;
            var client = GameLocator.SteamClientForGame(directory);
            if (client is null) return;
            var options = SteamEntry.LaunchOptions(directory);
            var restore = enable && SetupService.ReplacedEntries(directory).Count > 0;
            var message = enable ? Strings.SteamConfirmEnable : Strings.SteamConfirmDisable;
            if (restore) message += Environment.NewLine + Strings.SteamConfirmRestoreEntry;
            if (!await FluentDialogs.ConfirmAsync(_window, Strings.SteamEntryTakeover, message,
                Strings.SteamConfirmButton, Strings.CommonCancel))
                return;

            SteamEntryInfo.IsClosable = false;
            ShowCardInfo(SteamEntryInfo, InfoBarSeverity.Informational, Strings.SteamAutoWorking);
            if (restore) await SteamEntry.RestoreOriginalAsync(directory, _session.Log);
            await SteamEntry.UpdateLaunchOptionsAsync(client, directory, enable);

            var state = SteamLaunchOptions.Read(client, options);
            var expected = enable ? SteamLaunchOptionsState.Configured : SteamLaunchOptionsState.Removed;
            if (state != expected)
            {
                var failure = state == SteamLaunchOptionsState.Unavailable ? Strings.SteamLaunchOptionsReadFailed
                    : enable ? Strings.SteamLaunchOptionsNotDetected : Strings.SteamLaunchOptionsStillPresent;
                ShowCardInfo(SteamEntryInfo, InfoBarSeverity.Warning, failure);
                return;
            }
            ShowCardInfo(SteamEntryInfo, InfoBarSeverity.Success,
                enable ? Strings.SteamEntryInstalled : Strings.LauncherIsNotTheGameEntry);
        }
        catch (Exception failure)
        {
            ShowCardInfo(SteamEntryInfo, InfoBarSeverity.Error, failure.Message);
        }
        finally
        {
            SteamEntryInfo.IsClosable = true;
            _changingSteamEntry = false;
            _owner.UpdateStartAvailability();
            RefreshAll();
        }
    }


    private string ConfigurationKey(IEnumerable<(ExtensionEntry Entry, string Key)> snapshot, ExtensionLibrary? library = null)
    {
        IReadOnlyList<string> options;
        try
        {
            options = JvmSettings.Load(Path.Combine(_session.DataDirectory, JvmSettings.FileName)).Options();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            options = ["unreadable"];
        }

        return ExtensionLoadHistory.ConfigurationKey(snapshot, _session.GameJar,
            (library ?? _session.ActiveLibrary).State.SelectedResourcePack(), options);
    }

    private IReadOnlyList<Rwml.Win.Core.Extensions.ExtensionEntry> SafeEntries()
    {
        if (!_session.HasRwmlEngine) return [];
        try
        {
            return _session.ActiveLibrary.Entries();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _session.Log("Could not read extensions: " + failure.Message);
            return Array.Empty<Rwml.Win.Core.Extensions.ExtensionEntry>();
        }
    }

    private static string? StatusBrush(LoadState state) => state switch
    {
        LoadState.Passed => "SystemFillColorSuccessBrush",
        LoadState.Failed => "SystemFillColorCriticalBrush",
        _ => null,
    };

    private Border AddBadge(string label, string? brushKey)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var dot = new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (brushKey is null)
        {
            dot.Background = Brushes.Gray;
        }
        else
        {
            dot.SetResourceReference(Border.BackgroundProperty, brushKey);
        }

        var text = new TextBlock { Text = label };
        text.SetResourceReference(FrameworkElement.StyleProperty, "PillText");
        content.Children.Add(dot);
        content.Children.Add(text);

        var badge = new Border { Style = (Style)FindResource("Pill"), Child = content };
        BadgePanel.Children.Add(badge);
        return badge;
    }

    private async void StartClick(object sender, RoutedEventArgs e)
    {
        if (IsRunning)
        {
            await ConfirmCloseGameAsync();
            return;
        }
        if (_busy)
        {
            if (_activeLaunch is null)
            {
                _preparation?.Cancel();
                StartButton.IsEnabled = false;
                return;
            }
            if (_activeLaunch.HasExited) return;
            try
            {
                _activeLaunch.Stop();
                _cancelled = true;
                StartButton.IsEnabled = false;
            }
            catch (Exception failure)
            {
                ShowError(failure.Message);
            }
            return;
        }

        await StartGameAsync();
    }

    internal async Task StartGameAsync()
    {
        await (_initialLoad ??= LoadGameDetailsAsync());
        if (IsRwx)
        {
            await _owner.StartRwxAsync(GameDirectory);
            return;
        }

        if (IsActive) return;
        _session.ActivateEngineVersion();
        Expand();
        if (!await CanStartGameAsync()) return;
        if (IsActive) return;
        _session.ActivateEngineVersion();

        var steamClient = !_session.SessionMode ? GameLocator.SteamClientForGame(_session.GameDirectory) : null;
        if (steamClient is not null && ReadSteamOptions(steamClient) != SteamLaunchOptionsState.Configured)
            steamClient = null;
        await RunGameAsync(steamClient);
        if (_window.SteamPlay && _finishedSteamLaunch) _window.Close();
    }

    private async Task ConfirmCloseGameAsync()
    {
        if (_activeLaunch is not { } monitor || !StartButton.IsEnabled) return;

        StartButton.IsEnabled = false;
        try
        {
            if (!await FluentDialogs.ConfirmAsync(_window, Strings.CloseGame,
                Strings.ForceCloseGameConfirmation, Strings.ForceCloseGame, Strings.CommonCancel, danger: true))
            {
                return;
            }

            if (_activeLaunch != monitor || monitor.HasExited) return;

            monitor.Stop();
            _forceCloseRequested = true;
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
        finally
        {
            if (_activeLaunch == monitor && !_forceCloseRequested)
            {
                StartButton.IsEnabled = true;
            }
        }
    }

    private async Task<bool> CanStartGameAsync()
    {
        if (!TrySaveJvm(notify: false)) return false;

        var custom = LauncherSettings.Load().FindGame(GameDirectory)?.CustomExtensionDirectory;
        if (_session.HasRwmlEngine && !string.IsNullOrWhiteSpace(custom))
        {
            try { await Task.Run(() => LaunchService.VerifyExtensionDirectoryReadable(custom)); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowError(string.Format(Strings.CustomExtensionsReadFailed, custom, failure.Message));
                return false;
            }
        }

        if (_session.HasRwmlEngine && _session.ActiveLibrary.VersionSelectionRequired && !await ResolveVersionsAsync())
        {
            RefreshAll();
            return false;
        }

        if (!_session.HasGameExecutable)
        {
            ShowError(Strings.RustedWarfare64ExeWasNot);
            return false;
        }

        return true;
    }

    private async Task RunGameAsync(string? steamClient)
    {
        ++_refreshRevision;
        var hasEngine = _session.HasRwmlEngine;
        var snapshot = SafeEntries().Select(entry => (entry, ExtensionLoadHistory.Key(entry))).ToArray();
        var configuration = hasEngine ? ConfigurationKey(snapshot) : string.Empty;
        void RecordResult(LoadState result)
        {
            if (!hasEngine) return;
            _history!.Record(configuration, result, snapshot,
                _activeLaunch?.LoadedIds ?? [], _activeLaunch?.Problems ?? []);
            RefreshBadges(SafeEntries(), _session.FindJavaHome());
        }

        LaunchLog.Clear();
        LogExpander.Visibility = Visibility.Visible;
        LogExpander.IsExpanded = true;
        CopyLogButton.Content = Strings.CopyAll;
        using var preparation = new CancellationTokenSource();
        _preparation = preparation;
        _busy = true;
        _finishedSteamLaunch = false;
        _owner.UpdateStartAvailability();
        _cancelled = false;
        _forceCloseRequested = false;
        StartButton.Content = Strings.CancelLaunch;
        StartButton.IsEnabled = true;
        LoadingPanel.Visibility = Visibility.Visible;
        ProgressBar.Visibility = Visibility.Visible;
        ProgressBar.Value = 0;
        ProgressBar.IsIndeterminate = true;
        ProgressText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        ProgressText.Text = Strings.LauncherLoading;
        PercentText.Text = "";
        StageTitle.Text = steamClient is null ? Strings.PreparingJava : Strings.SteamStartRequested;
        StartHint.Text = string.Empty;

        try
        {
            using var job = steamClient is null ? GameProcessJob.Create(_session.Log) : null;
            var javaProgress = new Progress<JavaProgress>(update =>
            {
                if (_preparation != preparation || _activeLaunch is not null) return;
                StageTitle.Text = Strings.PreparingJava;
                ProgressText.Text = update.Stage;
                ProgressBar.IsIndeterminate = update.Total <= 0;
                ProgressBar.Value = update.Percent;
                PercentText.Text = update.Total > 0 ? update.Percent + "%" : "";
            });
            using ILaunchMonitor monitor = steamClient is null
                ? await LaunchService.StartGameAsync(_session.GameDirectory, _session.ForwardedArguments,
                    _session.Log, javaProgress, preparation.Token)
                : await SteamGameMonitor.StartAsync(steamClient, javaProgress, preparation.Token);
            ProgressBar.Value = 0;
            ProgressBar.IsIndeterminate = true;
            PercentText.Text = "";
            StageTitle.Text = Strings.StartingRWML;
            ProgressText.Text = Strings.LauncherLoading;
            _activeLaunch = monitor;
            _logTimer.Start();
            monitor.ProgressChanged += progress => Dispatcher.BeginInvoke(() =>
            {
                if (_activeLaunch == monitor && !_cancelled && !IsRunning) OnStagingProgress(progress);
            });
            if (monitor is LaunchMonitor local)
            {
                job?.Assign(local.Process, _session.Log);
                local.LineRead += line =>
                {
                    if (line.StartsWith("[rwml]", StringComparison.Ordinal)
                        || line.StartsWith("[rwml:1]", StringComparison.Ordinal)
                        || line.StartsWith("[builtin]", StringComparison.Ordinal))
                        _session.Log(line);
                };
            }
            else if (monitor is SteamGameMonitor { CurrentProgress: { } current })
            {
                OnStagingProgress(current);
            }

            var outcome = await monitor.WaitForStagingAsync();
            while (outcome.TimedOut && !_cancelled)
            {
                ProgressBar.IsIndeterminate = true;
                ProgressText.Text = Strings.StillWaitingForTheGame;
                outcome = await monitor.WaitForStagingAsync();
            }

            if (_cancelled)
            {
                await monitor.Completion;
                _finishedSteamLaunch = true;
                UpdateLog(monitor.RecentLog);
                LoadingPanel.Visibility = Visibility.Collapsed;
                StartHint.Text = Strings.LaunchCancelled;
                return;
            }

            if (outcome.Problems.Count > 0)
            {
                RecordResult(LoadState.Failed);
                ShowLaunchFailure(string.Join(Environment.NewLine, outcome.Problems));
                return;
            }

            if (outcome.Exited && !outcome.Completed)
            {
                throw new InvalidOperationException(Strings.TheGameExitedBeforeItWas + (outcome.ExitCode is int code ? " (" + code + ")" : ""));
            }
            if (outcome.ExitCode is int startupExitCode && startupExitCode != 0)
            {
                throw new InvalidOperationException(string.Format(Strings.GameExitCode, startupExitCode));
            }

            RecordResult(LoadState.Passed);
            var keepOpen = LauncherSettings.Load().KeepLauncherOpen;
            IsRunning = true;
            LoadingPanel.Visibility = Visibility.Collapsed;
            StartButton.IsEnabled = true;
            StartButton.Content = Strings.CloseGame;
            if (!keepOpen && !_owner.HasOtherActiveGame(this)) _window.Hide();

            var exitCode = await monitor.Completion;
            IsRunning = false;
            UpdateLog(monitor.RecentLog);
            if (exitCode != 0 && !_forceCloseRequested)
            {
                RecordResult(LoadState.Failed);
                if (!_window.IsVisible) _window.Show();
                ApplyLabels();
                ShowLaunchFailure(string.Format(Strings.GameExitCode, exitCode));
                return;
            }
            _finishedSteamLaunch = true;
            if (!_window.IsVisible) _window.Show();

            ApplyLabels();
            RefreshAll();
        }
        catch (GameAlreadyRunningException)
        {
            LoadingPanel.Visibility = Visibility.Collapsed;
            StartHint.Text = Strings.GameAlreadyRunning;
            ShowError(Strings.RustedWarfareIsAlreadyRunningClose);
        }
        catch (OperationCanceledException) when (preparation.IsCancellationRequested)
        {
            LoadingPanel.Visibility = Visibility.Collapsed;
            StartHint.Text = Strings.LaunchCancelled;
        }
        catch (Exception failure)
        {
            _session.Log("Launch failed: " + failure);
            RecordResult(LoadState.Failed);
            ShowLaunchFailure(failure.ToString());
        }
        finally
        {
            IsRunning = false;
            _logTimer.Stop();
            _preparation = null;
            _activeLaunch = null;
            _busy = false;
            StartButton.Content = Strings.LauncherStart;
            _owner.UpdateStartAvailability();
            _window.RefreshExtensionSections();
        }
    }

    private void OnStagingProgress(StagingProgress progress)
    {
        if (!_busy)
        {
            return;
        }

        ProgressBar.Visibility = Visibility.Visible;
        ProgressBar.IsIndeterminate = false;
        ProgressBar.Value = Math.Max(ProgressBar.Value, progress.Percent);
        StageTitle.Text = progress.Stage switch
        {
            "extensions" => Strings.LoadingExtensions,
            "engine" => Strings.StartingTheGameEngine,
            "ready" => Strings.GameReady,
            _ => Strings.LauncherLoading,
        };
        PercentText.Text = ProgressBar.Value + "%";
        ProgressText.Text = progress.Message;
    }

    private void UpdateLog(string text)
    {
        if (LaunchLog.Text == text) return;
        CopyLogButton.Content = Strings.CopyAll;
        var follow = LaunchLog.VerticalOffset + LaunchLog.ViewportHeight >= LaunchLog.ExtentHeight - 2;
        var offset = LaunchLog.VerticalOffset;
        var horizontal = LaunchLog.HorizontalOffset;
        LaunchLog.Text = text;
        if (follow) LaunchLog.ScrollToEnd();
        else LaunchLog.ScrollToVerticalOffset(offset);
        LaunchLog.ScrollToHorizontalOffset(horizontal);
    }

    private void ShowLaunchFailure(string detail)
    {
        _logTimer.Stop();
        LoadingPanel.Visibility = Visibility.Visible;
        ProgressBar.Visibility = Visibility.Collapsed;
        PercentText.Text = "";
        StartHint.Text = string.Empty;
        StageTitle.Text = Strings.LaunchFailed;
        ProgressText.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        ProgressText.Text = detail.Split(['\r', '\n'], 2)[0];
        var log = _activeLaunch?.RecentLog;
        LaunchLog.Text = string.IsNullOrEmpty(log) ? detail : detail + Environment.NewLine + Environment.NewLine + log;
        LogExpander.IsExpanded = true;
        CopyLogButton.Content = Strings.CopyAll;
        LaunchLog.ScrollToHome();
    }

    private void CopyLogClick(object sender, RoutedEventArgs e)
    {
        if (LaunchLog.Text.Length == 0) return;
        try
        {
            Clipboard.SetText(LaunchLog.Text);
            CopyLogButton.Content = Strings.Copied;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            CopyLogButton.Content = Strings.RetryCopy;
        }
    }

    private async Task<bool> ResolveVersionsAsync()
    {
        var archives = VersionGroup.Scan(_session.ActiveLibrary.Directory);
        var groups = VersionGroup.FromArchives(archives,
            _session.ActiveLibrary.State.SelectedVersions());
        if (groups.Count == 0)
        {
            _ = _session.ActiveLibrary.Entries();
            if (!_session.ActiveLibrary.VersionSelectionRequired)
            {
                return true;
            }

            ShowError(Strings.NoInstalledArchivesCanSatisfyThe);
            return false;
        }

        var dialog = new VersionDialog(groups);
        if (!await dialog.ShowForWindowAsync(_window))
        {
            return false;
        }

        try
        {
            foreach (var archive in dialog.SelectedArchives)
            {
                _session.ActiveLibrary.SelectVersion(archive);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
            return false;
        }

        _ = _session.ActiveLibrary.Entries();
        RefreshAll();
        return !_session.ActiveLibrary.VersionSelectionRequired;
    }

    private async void ChooseVersionClick(object sender, RoutedEventArgs e)
    {
        _session.VersionPrompted = true;
        await ResolveVersionsAsync();
    }

    private void SaveJvmClick(object sender, RoutedEventArgs e) => TrySaveJvm(notify: true);

    private bool TrySaveJvm(bool notify)
    {
        try
        {
            var settings = JvmSettings.Parse(MaxHeapBox.Text, InitialHeapBox.Text, StackBox.Text);
            settings.Save(Path.Combine(_session.DataDirectory, JvmSettings.FileName));
            if (notify)
            {
                RefreshBadges(SafeEntries(), _session.FindJavaHome());
                JvmStatus.Text = Strings.Saved;
                _session.Log("Saved JVM options.");
            }

            return true;
        }
        catch (Exception failure) when (failure is FormatException or OverflowException
            or ArgumentException)
        {
            ShowError(Strings.LauncherJvmInvalid);
            return false;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
            return false;
        }
    }

    private void OpenGameFolderClick(object sender, RoutedEventArgs e) => Open(GameDirectory);

    private void OpenDataFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_session.DataDirectory);
            Open(_session.DataDirectory);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
        }
    }

    private void OpenLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _session.EnsureLogExists();
            Open(_session.LogPath);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
        }
    }

    private void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true,
            });
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private void ShowError(string message) =>
        FluentDialogs.ShowInfo(_window, Strings.CommonError, message, Strings.CommonClose);
}
