using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Game;
using Rwml.Win.Launcher.Dialogs;
using Rwml.Win.Launcher.Localization;
using Wpf.Ui.Controls;

namespace Rwml.Win.Launcher.Pages.Launch;

public partial class LaunchLibraryPage
{
    private async void DetectGamesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var registered = LauncherSettings.Load().Games.Select(game => game.Directory).ToArray();
            using var cancellation = new CancellationTokenSource();
            var status = new System.Windows.Controls.TextBlock { Text = Strings.DetectGamesScanning, TextWrapping = TextWrapping.Wrap };
            var results = new StackPanel();
            var progress = new System.Windows.Controls.ProgressBar
            {
                IsIndeterminate = true,
                Height = 4,
                Margin = new Thickness(0, 12, 0, 0),
            };
            var content = new StackPanel { Width = 498 };
            content.Children.Add(status);
            content.Children.Add(progress);
            content.Children.Add(new ScrollViewer
            {
                MaxHeight = 280,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = results,
            });
            var dialog = new ContentDialog
            {
                Title = Strings.DetectAndAddGame,
                DialogMaxWidth = 560,
                Content = content,
                CloseButtonText = Strings.CommonCancel,
                DefaultButton = ContentDialogButton.Close,
            };
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var shown = FluentDialogs.ShowAsync(_window, dialog);
            var scan = Task.Run(() => DetectInstallations(registered, cancellation.Token), cancellation.Token);
            if (await Task.WhenAny(shown, scan) == shown)
            {
                cancellation.Cancel();
                try { await scan; }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                await shown;
                return;
            }

            progress.Visibility = Visibility.Collapsed;
            DetectedInstallation[] installations;
            try
            {
                installations = await scan;
            }
            catch (Exception failure)
            {
                status.Text = failure.Message;
                dialog.CloseButtonText = Strings.CommonClose;
                await shown;
                return;
            }

            status.Text = installations.Length == 0 ? Strings.DetectGamesNoResults : Strings.DetectGamesChoose;
            if (installations.Length == 0)
            {
                dialog.CloseButtonText = Strings.CommonClose;
            }
            else
            {
                dialog.PrimaryButtonText = Strings.AddGame;
                dialog.IsPrimaryButtonEnabled = true;
                foreach (var game in installations)
                {
                    selected.Add(game.Directory);
                    var label = new StackPanel();
                    label.Children.Add(new System.Windows.Controls.TextBlock
                    {
                        Text = game.IsRwx ? Strings.RwxGameType
                            : GameLocator.FolderName + " · " + (game.FromSteam ? "Steam" : Strings.DetectedGameLocal),
                    });
                    label.Children.Add(new System.Windows.Controls.TextBlock
                    {
                        Text = game.Version is null ? Strings.GameVersionUnknown : string.Format(Strings.GameVersionLabel, game.Version),
                    });
                    label.Children.Add(new System.Windows.Controls.TextBlock
                    {
                        Text = game.Directory, TextWrapping = TextWrapping.Wrap, MaxWidth = 445,
                    });
                    var check = new System.Windows.Controls.CheckBox
                    {
                        Content = label, IsChecked = true, Margin = new Thickness(0, 12, 0, 0),
                        VerticalContentAlignment = VerticalAlignment.Center,
                    };
                    check.Checked += (_, _) =>
                    {
                        selected.Add(game.Directory);
                        dialog.IsPrimaryButtonEnabled = true;
                    };
                    check.Unchecked += (_, _) =>
                    {
                        selected.Remove(game.Directory);
                        dialog.IsPrimaryButtonEnabled = selected.Count > 0;
                    };
                    results.Children.Add(check);
                }
            }

            if (await shown != ContentDialogResult.Primary) return;
            foreach (var game in installations.Where(game => selected.Contains(game.Directory)))
                await EditGameNameAsync(game.Directory, rename: false);
        }
        catch (Exception failure)
        {
            FluentDialogs.ShowInfo(_window, Strings.CommonError, failure.Message, Strings.CommonClose);
        }
    }

    private async void DownloadGameClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await FluentDialogs.ConfirmAsync(_window, Strings.DownloadAndAddGame, Strings.DownloadGameSteamHint,
                Strings.OpenSteamStore, Strings.CommonCancel)) return;

            Process.Start(new ProcessStartInfo($"https://store.steampowered.com/app/{GameLocator.SteamAppId}/") { UseShellExecute = true });
        }
        catch (Exception failure)
        {
            FluentDialogs.ShowInfo(_window, Strings.CommonError, failure.Message, Strings.CommonClose);
        }
    }

    private static DetectedInstallation[] DetectInstallations(
        IReadOnlyList<string> registered, CancellationToken cancellation)
    {
        var checkedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool IsRegistered(string directory) => registered.Any(path =>
        {
            var relative = Path.GetRelativePath(path, directory);
            return relative == "." || (!Path.IsPathRooted(relative) && relative != ".."
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        });

        IEnumerable<DetectedInstallation> Check(IEnumerable<string> candidates, bool fromSteam, bool includeOriginal = true)
        {
            foreach (var directory in candidates)
            {
                cancellation.ThrowIfCancellationRequested();
                if (IsRegistered(directory) || !checkedPaths.Add(directory)) continue;
                if (!GameLocator.IsGameDirectory(directory))
                {
                    if (IsRwxDirectory(directory))
                        yield return new DetectedInstallation(directory, ReadRwxVersion(directory), FromSteam: false, IsRwx: true);
                    continue;
                }

                if (!includeOriginal) continue;

                try
                {
                    VerifyGameDirectory(directory);
                }
                catch (Exception failure) when (failure is IOException or InvalidDataException
                    or UnauthorizedAccessException or InvalidOperationException)
                {
                    continue;
                }

                yield return new DetectedInstallation(directory, GameVersion.Read(directory), fromSteam);
            }
        }

        var steam = Check(GameLocator.SteamCandidates(), fromSteam: true).ToArray();
        var candidates = RwxCandidates().Concat(GameLocator.OtherCandidates())
            .Concat(LocalScanDirectories(IsRegistered, cancellation));
        return [.. steam, .. Check(candidates, fromSteam: false, includeOriginal: steam.Length == 0)];
    }

    private static IEnumerable<string> LocalScanDirectories(Func<string, bool> isRegistered, CancellationToken cancellation)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady)
            .Select(drive => drive.RootDirectory.FullName)
            .Concat(new[] { desktop, documents, Path.Combine(profile, "Downloads") });
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden,
        };

        foreach (var root in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var queue = new Queue<(string Path, int Depth)>();
            queue.Enqueue((root, 0));
            while (queue.TryDequeue(out var entry))
            {
                cancellation.ThrowIfCancellationRequested();
                if (isRegistered(entry.Path)) continue;
                yield return entry.Path;
                if (entry.Depth == 3 || GameLocator.IsGameDirectory(entry.Path) || IsRwxDirectory(entry.Path)) continue;

                try
                {
                    foreach (var child in Directory.EnumerateDirectories(entry.Path, "*", options))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        queue.Enqueue((child, entry.Depth + 1));
                    }
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    // A drive or directory can disappear during detection.
                }
            }
        }
    }

    private sealed record DetectedInstallation(string Directory, string? Version, bool FromSteam, bool IsRwx = false);
}
