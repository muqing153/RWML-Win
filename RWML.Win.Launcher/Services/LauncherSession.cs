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
    private ExtensionLibrary? _globalReference;

    internal bool UsesGlobalExtensions => LauncherSettings.Load().FindGame(GameDirectory)?.UseGlobalExtensions == true;
    internal ExtensionLibrary GlobalReference => _globalReference ??= CreateLibrary(
        LauncherSettings.GlobalExtensionDirectory, DataDirectory, Library.State);
    internal ExtensionLibrary ActiveLibrary => UsesGlobalExtensions ? GlobalReference : Library;

    private LauncherSession(string gameDirectory,
        bool sessionMode, bool managerMode, bool noLauncherMode,
        IReadOnlyList<string> forwarded, string[] startupArchives)
    {
        GameDirectory = gameDirectory;
        DataDirectory = HasGame ? Path.Combine(gameDirectory, "data") : LauncherSettings.DataRoot;
        ExtensionDirectory = HasGame ? Path.Combine(gameDirectory, "extensions")
            : Path.Combine(LauncherSettings.DataRoot, "extensions");
        SessionMode = sessionMode;
        ManagerMode = managerMode;
        NoLauncherMode = noLauncherMode;
        ForwardedArguments = forwarded;
        StartupArchives = startupArchives;

        Directory.CreateDirectory(DataDirectory);
        LanguagePreference = new LanguagePreference(DataDirectory);


        Library = CreateLibrary(ExtensionDirectory, DataDirectory);
        Repository = RepositoryClient.Open(Library, DataDirectory);
        WrapperVersion = AppInfo.SoftwareVersion;
        LogPath = Path.Combine(DataDirectory, "rwml-win.log");
        _log = new LauncherLog(LogPath);

        Log("Launcher started. Game directory: " + gameDirectory);
    }

    public string GameDirectory { get; }
    public bool HasGame => GameDirectory.Length > 0;

    public void ActivateEngineVersion() => RwmlVersion.UseEngineVersion(InstalledVersion);

    internal LauncherSession ForGame(string directory) =>
        new(directory, false, ManagerMode, NoLauncherMode, [], []);

    internal ExtensionLibrary LocalManagementLibrary()
    {
        var directory = GameExtensionScope.LocalDirectory(GameDirectory);
        return LauncherSettings.SameDirectory(directory, ExtensionDirectory) ? Library
            : CreateLibrary(directory, DataDirectory, Library.State);
    }

    internal static ExtensionLibrary CreateLibrary(string extensions, string data, ExtensionStateStore? state = null) =>
        new(extensions, data, validate: null, new ExtensionDependencyResolver(
            required => string.Format(Strings.ExtensionsUnresolvedDependency, required),
            () => Strings.ExtensionsSelfDependency), state);

    internal RepositoryClient OpenInstallRepository(string? gameDirectory) =>
        OpenInstallRepository(Repository.Location, gameDirectory, DataDirectory);

    internal static RepositoryClient OpenInstallRepository(Uri index, string? gameDirectory, string tempRoot)
    {
        var data = gameDirectory is null ? LauncherSettings.DataRoot : Path.Combine(gameDirectory, "data");
        var extensions = gameDirectory is null ? LauncherSettings.GlobalExtensionDirectory : Path.Combine(gameDirectory, "extensions");
        return new RepositoryClient(index, CreateLibrary(extensions, data),
            temporaryDirectory: Path.Combine(tempRoot, "repository-tmp"),
            catalogCacheDirectory: Path.Combine(tempRoot, "repository-cache"));
    }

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

    public IReadOnlyList<string> ForwardedArguments { get; private set; }

    public string[] StartupArchives { get; private set; }

    internal LanguagePreference LanguagePreference { get; }


    public ExtensionLibrary Library { get; }

    public RepositoryClient Repository { get; private set; }

    public string WrapperVersion { get; }

    public string InstalledVersion => !HasGame ? string.Empty
        : JarVersion.Read(GameJar) is { Length: > 0 } version ? version
        : GameInstaller.IsRwmlJar(GameJar) ? InstallState.Read(GameDirectory)?.Version ?? string.Empty
        : string.Empty;

    public string LogPath { get; }

    public bool VersionPrompted { get; set; }

    public string GameJar => Path.Combine(GameDirectory, GameLocator.JarName);

    public bool HasGameExecutable => HasGame && GameLocator.PreferredExecutable(GameDirectory) is not null;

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
        var forwarded = LaunchService.ForwardedArguments(arguments);
        var sessionMode = SteamLaunched(arguments) && !managerMode;
        var gameDirectory = ResolveGameDirectory(explicitDirectory, executable, sessionMode || noLauncherMode);
        var session = new LauncherSession(gameDirectory, sessionMode, managerMode, noLauncherMode,
            forwarded, []);
        LauncherCulture.Apply(session.LanguagePreference.Language);
        session.ActivateEngineVersion();
        // Explorer passes absolute file paths when files are dropped onto the executable.
        // Require an archive-only invocation so paths used as game option values stay intact.
        var startupArchives = !sessionMode && !noLauncherMode && forwarded.All(path =>
            Path.IsPathFullyQualified(path) && IsExtensionArchive(path))
            ? forwarded.ToArray()
            : [];
        session.StartupArchives = startupArchives;
        if (startupArchives.Length > 0) session.ForwardedArguments = [];
        return session;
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

    public string? FindJavaHome() => HasGame ? JavaRuntime.ResolveForLaunch(GameDirectory) : null;

    public bool IsEntryInstalled() => HasGame && SetupService.HasEntry(GameDirectory);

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

    private static string ResolveGameDirectory(string? explicitDirectory, string launcherPath, bool requiresGame)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            var full = Path.GetFullPath(explicitDirectory.Trim('"'));
            if (GameLocator.IsGameDirectory(full))
            {
                RememberExisting(full);
                return full;
            }

            throw new InvalidOperationException(
                "The selected game directory does not contain " + GameLocator.JarName + " and "
                + GameLocator.Executable + ":\n\n" + full);
        }

        var installed = LaunchService.InstalledGameDirectory(launcherPath);
        var settings = LauncherSettings.Load();
        var directory = (requiresGame ? installed : null)
            ?? (GameLocator.IsGameDirectory(settings.GameDirectory) ? settings.GameDirectory : null)
            ?? settings.Games.FirstOrDefault(game => GameLocator.IsGameDirectory(game.Directory))?.Directory
            ?? installed
            ?? (requiresGame ? GameLocator.Detect() : null);
        if (directory is not null)
        {
            directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            RememberExisting(directory);
            return directory;
        }

        if (requiresGame) throw new InvalidOperationException(Strings.ThisFolderDoesNotContainGame);
        return string.Empty;
    }

    private static void RememberExisting(string directory)
    {
        var settings = LauncherSettings.Load();
        if (settings.FindGame(directory) is not null) return;

        var name = Path.GetFileName(directory);
        var unique = name;
        for (var suffix = 2; settings.Games.Any(game =>
                 game.Name.Equals(unique, StringComparison.OrdinalIgnoreCase)); suffix++)
            unique = $"{name} ({suffix})";

        settings.Games.Add(new GameProfile(unique, directory, JavaRuntime.BundledHome(directory)));
        settings.GameDirectory ??= directory;
        settings.Save();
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
