using System.IO;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Installer.Services;

namespace Rwml.Win.Installer.Pages;

public partial class OptionsPage : UserControl
{
    public OptionsPage()
    {
        InitializeComponent();
        PathBox.Text = InstallService.GetDefaultInstallDirectory();
        UpdateDiskInfo();
    }

    internal InstallOptions? CollectInstallOptions()
    {
        var path = PathBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
                return null;
            return new InstallOptions(
                fullPath,
                DesktopCheck.IsChecked == true,
                StartMenuCheck.IsChecked == true);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择安装路径",
        };
        if (Directory.Exists(PathBox.Text))
            dialog.InitialDirectory = PathBox.Text;

        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            PathBox.Text = dialog.FolderName;
    }

    private void PathBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateDiskInfo();

    private void UpdateDiskInfo()
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(PathBox.Text.Trim()));
            var drive = new DriveInfo(root!);
            var payloadMb = InstallService.GetPayloadSize() / 1024 / 1024;
            DiskText.Text = $"可用空间 {drive.AvailableFreeString()} · 所需空间 {payloadMb} MB";
        }
        catch (Exception)
        {
            DiskText.Text = string.Empty;
        }
    }
}

internal static class DriveInfoExtensions
{
    public static string AvailableFreeString(this DriveInfo drive)
    {
        var gb = drive.AvailableFreeSpace / 1024.0 / 1024 / 1024;
        return gb >= 1 ? $"{gb:0.#} GB" : $"{drive.AvailableFreeSizeMb()} MB";
    }

    private static long AvailableFreeSizeMb(this DriveInfo drive) =>
        drive.AvailableFreeSizeBytes() / 1024 / 1024;

    private static long AvailableFreeSizeBytes(this DriveInfo drive) => drive.AvailableFreeSpace;
}