using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Config;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Localization;
using Button = Wpf.Ui.Controls.Button;

namespace Rwml.Win.Launcher.Pages.Launch;

public partial class LaunchLibraryPage
{
    private readonly HashSet<string> _runningRwx = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _rwxStartButtons = new(StringComparer.OrdinalIgnoreCase);

    private static string RwxExecutable(string directory) => Path.Combine(directory, "RWX.exe");

    private static bool IsRwxDirectory(string directory) => File.Exists(RwxExecutable(directory));

    private static string? ReadRwxVersion(string directory)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(RwxExecutable(directory)).ProductVersion;
        }
        catch (Exception failure) when (failure is IOException or Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<string> RwxCandidates()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady))
        {
            yield return Path.Combine(drive.RootDirectory.FullName, "Program Files", "RWX");
            yield return Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)", "RWX");
        }

        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "RWX");
    }

    private void AddRwxCard(GameProfile game, bool isDefault, bool expanded)
    {
        if (!IsRwxDirectory(game.Directory))
        {
            AddUnavailableCard(game, Strings.RwxMissingExecutable);
            return;
        }

        var details = new StackPanel();
        AddRwxText(details, game.Name + (isDefault ? " · " + Strings.DefaultGame : ""), "BodyStrong");
        AddRwxText(details, Strings.RwxGameType, "Muted");
        var version = ReadRwxVersion(game.Directory);
        if (!string.IsNullOrWhiteSpace(version))
            AddRwxText(details, string.Format(Strings.GameVersionLabel, version), "Muted");
        AddRwxText(details, game.Directory, "Muted");

        var start = new Button
        {
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary,
            VerticalAlignment = VerticalAlignment.Top,
            MinWidth = 96,
            Margin = new Thickness(16, 0, 8, 0),
        };
        start.SetResourceReference(Control.PaddingProperty, "ControlPadding");
        start.Click += async (_, _) => await StartRwxAsync(game.Directory);
        _rwxStartButtons[game.Directory] = start;

        var header = new DockPanel();
        DockPanel.SetDock(start, Dock.Right);
        header.Children.Add(start);
        header.Children.Add(details);

        var content = new StackPanel();
        AddRwxText(content, Strings.RwxGameFeatures, "BodySecondary");
        AddRwxText(content, Strings.RwxLauncherLimits, "Muted", new Thickness(0, 8, 0, 0));
        var open = new Button { Content = Strings.OpenGameFolder, Margin = new Thickness(0, 12, 0, 0) };
        open.SetResourceReference(Control.PaddingProperty, "ControlPadding");
        open.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(game.Directory) { UseShellExecute = true })?.Dispose();
            }
            catch (Win32Exception failure)
            {
                FluentDialogs.ShowInfo(_window, Strings.CommonError, failure.Message, Strings.CommonClose);
            }
        };
        content.Children.Add(open);

        GameCards.Children.Add(new Wpf.Ui.Controls.CardExpander
        {
            Header = header,
            Content = content,
            ContextMenu = CreateGameMenu(game.Directory),
            IsExpanded = expanded,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 8),
        });
    }

    private static void AddRwxText(StackPanel panel, string text, string style, Thickness margin = default)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
        label.SetResourceReference(StyleProperty, style);
        panel.Children.Add(label);
    }

    private async Task StartRwxAsync(string directory)
    {
        if (!_runningRwx.Add(directory)) return;
        UpdateStartAvailability();
        try
        {
            if (!IsRwxDirectory(directory)) throw new FileNotFoundException(Strings.RwxMissingExecutable);
            using var process = Process.Start(new ProcessStartInfo(RwxExecutable(directory))
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException(Strings.LaunchFailed);
            await process.WaitForExitAsync();
        }
        catch (Exception failure) when (failure is IOException or Win32Exception or InvalidOperationException)
        {
            FluentDialogs.ShowInfo(_window, Strings.LaunchFailed, failure.Message, Strings.CommonClose);
        }
        finally
        {
            _runningRwx.Remove(directory);
            UpdateStartAvailability();
        }
    }
}
