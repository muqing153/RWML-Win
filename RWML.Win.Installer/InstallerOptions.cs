namespace Rwml.Win.Installer;

/// <summary>安装器命令行参数。</summary>
internal sealed record InstallerOptions(bool Uninstall)
{
    public static InstallerOptions Parse(string[] args) =>
        new(args.Any(IsUninstall));

    private static bool IsUninstall(string arg) =>
        arg is "--uninstall" or "/uninstall";
}