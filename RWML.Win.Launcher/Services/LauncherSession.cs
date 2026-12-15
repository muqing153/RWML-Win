using Rwml.Win.Launcher.Localization;
using System.IO;
using Rwml.Win.Core;
using Rwml.Win.Core.Config;
using Rwml.Win.Core.Extensions;
using Rwml.Win.Core.Game;
using Rwml.Win.Core.Launch;
using Rwml.Win.Core.Repository;
using Rwml.Win.Launcher.Dialogs;

namespace Rwml.Win.Launcher.Services;

/// <summary>
/// Per-process launcher state: the game directory, localization, extension catalog, repository
/// client and the optional Steam handoff plan.
/// </summary>
public sealed class LauncherSession : IDisposable
{
    private readonly LauncherLog _log;

    private LauncherSession(string gameDirectory, string? explicitDirectory,
        bool sessionMode, bool managerMode, bool noLauncherMode,
        IReadOnlyList<string> forwarded, string[] startupArchives)
    {
        GameDirectory = gameDirectory;
        DataDirectory = Path.Combine(gameDirectory, "data");
        ExtensionDirectory = Path.Combine(gameDirectory, "extensions");
        SessionMode = sessionMode;
        ManagerMode = managerMode;
        NoLauncherMode = noLauncherMode;
        ForwardedArguments = forwarded;
        StartupArchives = startupArchives;

        Directory.CreateDirectory(DataDirectory);
        LanguagePreference = new LanguagePreference(DataDirectory);
        LauncherCulture.Apply(LanguagePreference.Language);

        // The engine version is read straight from the installed jar, while the launcher's own
        // software version is defined by the build (AppInfo.SoftwareVersion). Keeping them separate
        // means a swapped engine jar is always reported with its real version.
        var engineVersion = JarVersion.Read(Path.Combine(gameDirectory, GameLocator.JarName));
        RwmlVersion.UseEngineVersion(engineVersion);

        var dependencyResolver = new ExtensionDependencyResolver(
            required => string.Format(Strings.ExtensionsUnresolvedDependency, required),
            () => Strings.ExtensionsSelfDependency);
        Library = new ExtensionLibrary(ExtensionDirectory, DataDirectory, validate: null, dependencyResolver);
        Repository = RepositoryClient.Open(Library, DataDirectory);
        WrapperVersion = AppInfo.SoftwareVersion;
        // Only trust a recorded version when the current jar really is the RWML engine, so a
        // leftover install record after a restore never reports a phantom engine version.
        InstalledVersion = engineVersion.Length > 0
            ? engineVersion
            : (GameInstaller.IsRwmlJar(Path.Combine(gameDirectory, GameLocator.JarName))
                ? InstallState.Read(gameDirectory)?.Version ?? string.Empty
                : string.Empty);
        LogPath = Path.Combine(DataDirectory, "rwml-win.log");
        _log = new LauncherLog(LogPath);

        if (!string.IsNullOrWhiteSpace(explicitDirectory)
            && GameLocator.IsGameDirectory(explicitDirectory))
        {
            var settings = LauncherSettings.Load();
            if (!string.Equals(settings.GameDirectory, gameDirectory, StringComparison.OrdinalIgnoreCase))
            {
                settings.GameDirectory = gameDirectory;
                settings.Save();
            }
        }

        Log("Launcher started. Game directory: " + gameDirectory);
    }

    public string GameDirectory { get; }

    public string DataDirectory { get; }

    public string ExtensionDirectory { get; }

    /// <summary>
    /// True when Steam started the wrapper (the launcher is the game executable). The launcher
    /// shows its page first, then hides the window once the game starts and stays alive for the
    /// lifetime of the Steam session.
    /// </summary>
    public bool SessionMode { get; }

    public bool ManagerMode { get; }

    /// <summary>
    /// True when <c>--rwml-no-launcher</c> was supplied: skip the WPF window and start the game
    /// directly. The Steam session is still kept by staying alive until the game exits.
    /// </summary>
    public bool NoLauncherMode { get; }

    public IReadOnlyList<string> ForwardedArguments { get; }

    public string[] StartupArchives { get; }

    internal LanguagePreference LanguagePreference { get; }


    public ExtensionLibrary Library { get; }

    public RepositoryClient Repository { get; private set; }

    public string WrapperVersion { get; }

    public string InstalledVersion { get; }

    public string LogPath { get; }

    public bool VersionPrompted { get; set; }

    public string GameJar => Path.Combine(GameDirectory, GameLocator.JarName);

    public bool HasGameExecutable => GameLocator.PreferredExecutable(GameDirectory) is not null;

    public static LauncherSession Create(IReadOnlyList<string> arguments)
    {
        var explicitDirectory = Option(arguments, "--game-dir");
        var managerMode = arguments.Any(argument =>
            argument.Equals(LaunchService.ManagerFlag, StringComparison.OrdinalIgnoreCase));
        // Supplying --rwml-no-launcher skips the WPF window and starts the game headlessly.
        var noLauncherMode = arguments.Any(argument =>
            argument.Equals(LaunchService.NoLauncher, StringComparison.OrdinalIgnoreCase));

        var executable = Environment.ProcessPath
            ?? Path.Combine(AppContext.BaseDirectory, "RWML.Launcher.exe");
        var gameDirectory = ResolveGameDirectory(explicitDirectory, executable);
        var forwarded = LaunchService.ForwardedArguments(arguments);
        var sessionMode = SteamLaunched(arguments) && !managerMode;
        // Explorer passes absolute file paths when files are dropped onto the executable.
        // Require an archive-only invocation so paths used as game option values stay intact.
        var startupArchives = !sessionMode && !noLauncherMode && forwarded.All(path =>
            Path.IsPathFullyQualified(path) && IsExtensionArchive(path))
            ? forwarded.ToArray()
            : [];
        return new LauncherSession(gameDirectory, explicitDirectory, sessionMode,
            managerMode, noLauncherMode, startupArchives.Length == 0 ? forwarded : [], startupArchives);
    }

    internal static bool IsExtensionArchive(string path) =>
        path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Steam sets <c>SteamClientLaunch=1</c> (and <c>SteamGameId</c>) in the environment of the
    /// process it starts. That is how the wrapper distinguishes Steam's Play button from the user
    /// double-clicking the game executable, which should open the launcher window instead.
    /// </summary>
    private static bool SteamLaunched(IReadOnlyList<string> arguments)
    {
        if (arguments.Any(argument =>
                argument.Equals(LaunchService.ShimFlag, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("SteamClientLaunch"), "1",
                StringComparison.Ordinal))
        {
            return true;
        }

        var gameId = Environment.GetEnvironmentVariable("SteamGameId");
        return !string.IsNullOrWhiteSpace(gameId) && gameId != "0";
    }

    public string? FindJavaHome() => JavaRuntime.Resolve(GameDirectory);

    public string? BundledJavaHome() => JavaRuntime.BundledHome(GameDirectory);

    public bool IsEntryInstalled() => SetupService.HasEntry(GameDirectory);

    public void UseRepositoryIndex(string url)
    {
        RepositoryConfig.SetIndex(DataDirectory, url);
        var previous = Repository;
        Repository = RepositoryClient.Open(Library, DataDirectory);
        previous.Dispose();
        Log("Repository index changed to " + Repository.Location);
    }

    public void Log(string message) => _log.Write(message);

    public void EnsureLogExists() => _log.EnsureExists();

    public void ClearLog() => _log.Clear();

    public void Dispose() => Repository.Dispose();

    private static string ResolveGameDirectory(string? explicitDirectory, string launcherPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            var full = Path.GetFullPath(explicitDirectory.Trim('"'));
            if (GameLocator.IsGameDirectory(full))
            {
                return full;
            }

            throw new InvalidOperationException(
                "The selected game directory does not contain " + GameLocator.JarName + " and "
                + GameLocator.Executable + ":\n\n" + full);
        }

        // The wrapper knows where it was installed, so its own location beats a stale setting.
        var installed = LaunchService.InstalledGameDirectory(launcherPath);
        if (installed is not null)
        {
            return installed;
        }

        var settings = LauncherSettings.Load();
        if (!string.IsNullOrWhiteSpace(settings.GameDirectory)
            && GameLocator.IsGameDirectory(settings.GameDirectory))
        {
            return Path.GetFullPath(settings.GameDirectory);
        }

        var detected = GameLocator.Detect();
        return detected ?? PromptForGameDirectory();
    }

    private static string PromptForGameDirectory()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Strings.SelectTheRustedWarfareGameFolder,
            Multiselect = false,
        };

        while (true)
        {
            if (dialog.ShowDialog() != true)
            {
                throw new OperationCanceledException();
            }

            var selected = dialog.FolderName;
            if (GameLocator.IsGameDirectory(selected))
            {
                return Path.GetFullPath(selected);
            }

            var message = Strings.ChooseGameFolderAgain;
            // Early bootstrap, before any window exists: show a plain message box synchronously
            // so the folder-selection loop can wait for the user.
            System.Windows.MessageBox.Show(message, "RWML",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    private static string? Option(IReadOnlyList<string> arguments, string name)
    {
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (argument.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return index + 1 < arguments.Count ? arguments[index + 1] : null;
            }

            if (argument.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                return argument[(name.Length + 1)..];
            }
        }

        return null;
    }
}
