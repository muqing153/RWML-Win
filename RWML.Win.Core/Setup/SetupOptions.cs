namespace Rwml.Win.Core.Setup;

/// <summary>What the installer was asked to do.</summary>
public enum SetupMode
{
    Ui,
    Detect,
    Install,
    Repair,
    Restore,
    Help,
}

/// <summary>Where <c>game-lib.jar</c> comes from.</summary>
public enum PayloadMode
{
    Embedded,
    Download,
    Local,
}

/// <summary>
/// Command line of the installer. Parsing follows the original WinForms setup exactly for the
/// switches both share, and adds wrapper-only switches for local payloads and Java provisioning.
/// No arguments opens the interface.
/// </summary>
public sealed record SetupOptions(
    SetupMode Mode,
    string? Directory,
    PayloadMode Payload,
    string? Jar,
    string? Tag,
    bool InstallJava)
{
    public const string HelpText =
        "rwml-setup [--install|--repair|--restore] [--dir <游戏目录>]\n"
        + "  --detect            自动定位游戏并输出目录\n"
        + "  --install, --silent 安装启动器、Steam 垫片与 RWML 引擎\n"
        + "  --repair            仅重装启动器与 Steam 垫片\n"
        + "  --restore           恢复原版 game-lib.jar 与可执行文件\n"
        + "  --jar <路径>        使用本地的 game-lib.jar\n"
        + "  --download          从 GitHub 下载最新 game-lib.jar\n"
        + "  --embedded          使用安装包内置的 game-lib.jar\n"
        + "  --tag <标签>        下载指定 GitHub 发行版\n"
        + "  --java              可选：预先安装 Java 25 到游戏目录\n"
        + "无参数时打开安装界面。";

    public static SetupOptions Parse(IReadOnlyList<string> args)
    {
        var mode = args.Count == 0 ? SetupMode.Ui : SetupMode.Help;
        var payload = PayloadMode.Embedded;
        string? directory = null;
        string? jar = null;
        string? tag = null;
        var java = false;

        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            switch (argument.ToLowerInvariant())
            {
                case "--detect":
                    mode = SetupMode.Detect;
                    break;
                case "--install":
                case "--silent":
                    mode = SetupMode.Install;
                    break;
                case "--repair":
                    mode = SetupMode.Repair;
                    break;
                case "--restore":
                    mode = SetupMode.Restore;
                    break;
                case "--help":
                case "-h":
                case "/?":
                    mode = SetupMode.Help;
                    break;
                case "--download":
                    payload = PayloadMode.Download;
                    break;
                case "--embedded":
                    payload = PayloadMode.Embedded;
                    break;
                case "--java":
                    java = true;
                    break;
                case "--jar":
                    if (index + 1 < args.Count)
                    {
                        payload = PayloadMode.Local;
                        jar = args[++index].Trim('"');
                    }

                    break;
                case "--tag":
                    if (index + 1 < args.Count)
                    {
                        tag = args[++index].Trim('"');
                    }

                    break;
                case "--dir":
                    if (index + 1 < args.Count)
                    {
                        directory = args[++index].Trim('"');
                    }

                    break;
                default:
                    if (directory is null && !argument.StartsWith("--", StringComparison.Ordinal)
                        && !argument.StartsWith("-", StringComparison.Ordinal))
                    {
                        directory = argument.Trim('"');
                    }

                    break;
            }
        }

        return new SetupOptions(mode, directory, payload, jar, tag, java);
    }
}
