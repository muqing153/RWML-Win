using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages;

public partial class SettingsPage : UserControl
{
    private readonly LauncherSession _session;
    private readonly MainWindow _window;
    private readonly UiText _text;
    private bool _applying;
    private bool _busy;

    public SettingsPage(LauncherSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        _text = session.Text;
        InitializeComponent();
        ApplyLabels();
        LoadLanguage();
        RefreshJava();
        RefreshWrapper();
    }

    private void ApplyLabels()
    {
        PageTitle.Text = _text.T("Settings", "设置");
        PageSubtitle.Text = _text.T("Launcher preferences, runtime and paths.",
            "启动器偏好、运行时和路径。");
        LanguageTitle.Text = _text.T("Language", "语言");
        LanguageHint.Text = _text.T(
            "The same preference is read by the game, so the launcher and RWML always agree.",
            "游戏与启动器共用同一语言偏好，因此两者始终一致。");
        JavaTitle.Text = _text.T("Java runtime", "Java 运行时");
        JavaHint.Text = _text.T(
            "RWML needs Java 25. Installing it next to the game avoids a download on the next launch.",
            "RWML 需要 Java 25。安装到游戏目录可避免下次启动时下载。");
        ProvisionButton.Content = _text.T("Install Java 25 next to the game", "在游戏目录安装 Java 25");
        DetectButton.Content = _text.T("Detect installed runtimes", "检测已安装运行时");
        OpenRuntimeButton.Content = _text.T("Open runtime folder", "打开运行时目录");
        FolderTitle.Text = _text.T("Game folder", "游戏目录");
        FolderHint.Text = _text.T(
            "Changing the folder restarts the launcher. Extensions and saves stay where they are.",
            "更改目录将重启启动器。扩展与存档保持原位置不变。");
        ChangeFolderButton.Content = _text.T("Choose folder…", "选择目录…");
        OpenDataButton.Content = _text.T("Open data folder", "打开数据目录");
        OpenGameButton.Content = _text.T("Open game folder", "打开游戏目录");
        WrapperTitle.Text = _text.T("Wrapper", "包装器");
        LogTitle.Text = _text.T("Launcher log: ", "启动器日志：") + _session.LogPath;
        OpenLogButton.Content = _text.M("launcher.diagnostics");
        ClearLogButton.Content = _text.T("Clear log", "清空日志");
        FolderPath.Text = _session.GameDirectory;
    }

    private void LoadLanguage()
    {
        _applying = true;
        var choices = Rwml.Win.Core.Localization.Messages.Choices
            .Select(choice => new LanguageChoice(choice.Tag,
                choice.Tag == "system"
                    ? _text.T("System default", "系统默认")
                    : choice.Name))
            .ToArray();
        LanguageBox.ItemsSource = choices;
        LanguageBox.SelectedItem = choices.FirstOrDefault(choice => choice.Tag == _session.Messages.Language)
            ?? choices[0];
        _applying = false;
    }

    private void RefreshJava()
    {
        var bundled = _session.BundledJavaHome();
        var current = _session.FindJavaHome();
        var feature = JavaRuntime.VersionOf(current);
        if (current is null)
        {
            JavaStatus.Text = _text.T("No Java 25 runtime found yet.", "尚未找到 Java 25 运行时。");
        }
        else
        {
            var source = bundled is not null
                ? _text.T("bundled with the game", "随游戏目录安装")
                : _text.T("system or cached runtime", "系统或缓存运行时");
            JavaStatus.Text = _text.T("Java ", "Java ") + feature + " · " + source + "\n" + current;
        }

        OpenRuntimeButton.IsEnabled = bundled is not null;
        // Provision only when no usable runtime (bundled, system or cached) exists at all.
        ProvisionButton.IsEnabled = !_busy && current is null;
        if (_busy)
        {
            ProvisionButton.IsEnabled = false;
        }
    }

    private void RefreshWrapper()
    {
        var entry = _session.IsEntryInstalled();
        WrapperInfo.Text = _text.T(
            "Software " + _session.WrapperVersion
            + " · engine (game-lib.jar) " + (string.IsNullOrEmpty(_session.InstalledVersion)
                ? _text.T("not installed", "未安装")
                : _session.InstalledVersion)
            + " · " + (entry
                ? _text.T("game entry installed", "已接管游戏入口")
                : _text.T("not installed as game entry", "未接管游戏入口")),
            "软件版本 " + _session.WrapperVersion
            + " · 引擎（game-lib.jar） " + (string.IsNullOrEmpty(_session.InstalledVersion)
                ? "未安装"
                : _session.InstalledVersion)
            + " · " + (entry ? "已接管游戏入口" : "未接管游戏入口"));
    }

    private void LanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applying || LanguageBox.SelectedItem is not LanguageChoice choice)
        {
            return;
        }

        try
        {
            _session.Messages.SetLanguage(choice.Tag);
            _session.Log("Language changed to " + choice.Tag);
            Dispatcher.BeginInvoke(new Action(() => _window.RefreshUi()));
        }
        catch (ArgumentException failure)
        {
            ShowError(failure.Message);
        }
    }

    private async void ProvisionClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        if (!await FluentDialogs.ConfirmAsync(_window,
                _text.T("Install Java 25", "安装 Java 25"),
                _text.T("Java 25 will be downloaded from Adoptium and installed under the game folder. Continue?",
                    "将从 Adoptium 下载 Java 25 并安装到游戏目录，是否继续？"),
                _text.T("Install", "安装"), _text.M("common.cancel")))
        {
            return;
        }

        _busy = true;
        ProvisionButton.IsEnabled = false;
        JavaProgress.Visibility = Visibility.Visible;
        JavaProgress.IsIndeterminate = true;
        JavaProgressText.Visibility = Visibility.Visible;
        JavaProgressText.Text = _text.T("Preparing Java 25…", "正在准备 Java 25…");
        try
        {
            var progress = new Progress<JavaProgress>(value =>
            {
                JavaProgress.IsIndeterminate = value.Total <= 0;
                if (value.Total > 0)
                {
                    JavaProgress.Value = value.Percent;
                }

                JavaProgressText.Text = value.Stage;
            });
            var home = await JavaRuntime.ProvisionBundledAsync(_session.GameDirectory,
                progress: progress);
            _session.Log("Installed Java 25: " + home);
            JavaProgressText.Text = _text.T("Java 25 is ready: ", "Java 25 已就绪：") + home;
            RefreshWrapper();
        }
        catch (Exception failure)
        {
            JavaProgressText.Text = failure.Message;
            _session.Log("Java provisioning failed: " + failure);
        }
        finally
        {
            _busy = false;
            JavaProgress.IsIndeterminate = false;
            JavaProgress.Visibility = Visibility.Collapsed;
            RefreshJava();
        }
    }

    private void DetectClick(object sender, RoutedEventArgs e)
    {
        RefreshJava();
        JavaProgressText.Visibility = Visibility.Visible;
        JavaProgressText.Text = _session.FindJavaHome() is { } home
            ? _text.T("Using ", "正在使用 ") + home
            : _text.T("Still no Java 25 runtime. Install one or let the game download it.",
                "仍未找到 Java 25 运行时。请安装，或让游戏自动下载。");
    }

    private void OpenRuntimeClick(object sender, RoutedEventArgs e)
    {
        var runtime = Path.Combine(_session.GameDirectory, JavaRuntime.RuntimeDirectoryName);
        if (Directory.Exists(runtime))
        {
            Open(runtime);
        }
    }

    private void ChangeFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = _text.T("Select the Rusted Warfare game folder", "选择 Rusted Warfare 游戏目录"),
            Multiselect = false,
        };
        if (dialog.ShowDialog(_window) != true)
        {
            return;
        }

        if (!GameLocator.IsGameDirectory(dialog.FolderName))
        {
            ShowError(_text.T(
                "This folder does not contain game-lib.jar and Rusted Warfare.exe.",
                "该目录中缺少 game-lib.jar 和 Rusted Warfare.exe。"));
            return;
        }

        if (_session.SessionMode)
        {
            ShowError(_text.T(
                "Steam started this launcher as the game executable, so the folder cannot be changed now. Run RWML-Setup again to move the installation.",
                "Steam 已将当前启动器作为游戏入口启动，无法立即更改目录。请重新运行安装程序以迁移安装。"));
            return;
        }

        var settings = LauncherSettings.Load();
        settings.GameDirectory = Path.GetFullPath(dialog.FolderName);
        try
        {
            settings.Save();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ShowError(failure.Message);
            return;
        }

        RestartLauncher();
    }

    private void RestartLauncher()
    {
        var executable = Environment.ProcessPath
            ?? Path.Combine(AppContext.BaseDirectory, "RWML.Launcher.exe");
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
            });
            Application.Current.Shutdown(0);
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private void OpenDataClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_session.DataDirectory);
        Open(_session.DataDirectory);
    }

    private void OpenGameClick(object sender, RoutedEventArgs e) => Open(_session.GameDirectory);

    private void OpenLogClick(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_session.LogPath))
        {
            File.WriteAllText(_session.LogPath, string.Empty);
        }

        Open(_session.LogPath);
    }

    private void ClearLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            File.WriteAllText(_session.LogPath, string.Empty);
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
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
        }
        catch (Exception failure)
        {
            ShowError(failure.Message);
        }
    }

    private void ShowError(string message) =>
        FluentDialogs.ShowInfo(_window, _text.M("common.error"), message, _text.M("common.close"));

    private sealed record LanguageChoice(string Tag, string Label);
}
