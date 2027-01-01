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
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ExtensionLibrary> _references =
        new(StringComparer.OrdinalIgnoreCase);

    internal ExtensionLibrary ActiveLibrary => LibraryFor(LauncherSettings.Load().FindGame(GameDirectory));

    internal ExtensionLibrary LibraryFor(GameProfile? profile) =>
        profile?.ExtensionDirectoryOverride is { } directory
            ? _references.GetOrAdd(directory, path => CreateLibrary(path, DataDirectory, Library.State))
            : Library;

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
        if (gameDirectory is not null && !GameInstaller.HasRwmlEngine(gameDirectory))
            throw new InvalidOperationException(Strings.RwmlEngineRequiredForExtensions);

        var data = gameDirectory is null ? LauncherSettings.DataRoot : Path.Combine(gameDirectory, "data");
        var extensions = gameDirectory is null ? LauncherSettings.GlobalExtensionDirectory : GameExtensionScope.LocalDirectory(gameDirectory);
        return new RepositoryClient(index, CreateLibrary(extensions, data),
            temporaryDirectory: Path.Combine(tempRoot, "repository-tmp"),
            catalogCacheDirectory: Path.Combine(tempRoot, "repository-cache"));
    }

    internal IReadOnlyList<ExtensionInstallTarget> ReadExtensionInstallTargets()
    {
        var targets = new List<ExtensionInstallTarget>();
        var games = LauncherSettings.Load().Games;
        AddTarget(null, Strings.InstallToGlobal);
        foreach (var game in games)
            AddTarget(game.Directory, game.Name);
        if (HasGame && !games.Any(game => LauncherSettings.SameDirectory(game.Directory, GameDirectory)))
            AddTarget(GameDirectory, Path.GetFileName(GameDirectory));
        return targets;

        void AddTarget(string? directory, string name)
        {
            if (directory is not null && !GameInstaller.HasRwmlEngine(directory)) return;
            try
            {
                using var repository = OpenInstallRepository(directory);
                targets.Add(new ExtensionInstallTarget(directory, name, repository.Library.Entries()));
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                Log("Could not read extensions in " + name + ": " + failure.Message);
            }
        }
    }

    internal async Task<InstallReport?> UpdateExtensionAsync(string id, string? directory, TransferProgress progress)
    {
        if (directory is null && !GlobalExtensionInstall.CanWrite())
        {
            await GlobalExtensionInstall.RunElevatedAsync(Repository.Location, id, string.Empty);
            return null;
        }

        using var repository = OpenInstallRepository(directory);
        return await repository.InstallAsync(id, progress);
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

    public string InstalledVersion => !HasRwmlEngine ? string.Empty
        : JarVersion.Read(GameJar) is { Length: > 0 } version ? version
        : InstallState.Read(GameDirectory)?.Version ?? string.Empty;

    public string LogPath { get; }

    public bool VersionPrompted { get; set; }

    public string GameJar => GameInstaller.EnginePath(GameDirectory);

    internal bool HasRwmlEngine => HasGame && GameInstaller.HasRwmlEngine(GameDirectory);

    public bool HasGameExecutable => HasGame && (RwxGame.IsDirectory(GameDirectory) || GameLocator.PreferredExecutable(GameDirectory) is not null);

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
        var gameDirectory = ResolveGameDirectory(explicitDirectory, executable, sessionMode, noLauncherMode);
        var session = new LauncherSession(gameDirectory, sessionMode, managerMode, noLauncherMode,
            forwarded, []);
        session.ActivateEngineVersion();
        // Explorer passes absolute file paths when files are dropped onto the executable.
        // Require an archive-only invocation so paths used as game option values stay intact.
        var startupArchives = !sessionMode && !noLauncherMode && forwarded.All(IsImportArchive)
            ? forwarded.ToArray()
            : [];
        session.StartupArchives = startupArchives;
        if (startupArchives.Length > 0) session.ForwardedArguments = [];
        return session;
    }

    internal static bool IsMod(string path) => path.EndsWith(".rwmod", StringComparison.OrdinalIgnoreCase);

    internal static bool IsImportArchive(string path) =>
        Path.IsPathFullyQualified(path) && (IsExtensionArchive(path) || IsMod(path));

    internal static bool IsExtensionArchive(string path) =>
        path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Steam sets <c>SteamClientLaunch=1</c> (and <c>SteamGameId</c>) in the environment of the
    /// process it starts. That is how the wrapper distinguishes Steam's Play button from the user
    /// double-clicking the game executable, which should open the launcher window instead.
    /// </summary>
    internal static bool SteamLaunched(IReadOnlyList<string> arguments)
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

    private static string ResolveGameDirectory(string? explicitDirectory, string launcherPath, bool sessionMode, bool noLauncherMode)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            var full = Path.GetFullPath(explicitDirectory.Trim('"'));
            if (GameLocator.IsSupportedDirectory(full))
                return full;

            throw new InvalidOperationException(
                "The selected game directory does not contain " + GameLocator.JarName + " and "
                + GameLocator.Executable + ":\n\n" + full);
        }

        var settings = LauncherSettings.Load();
        if (!sessionMode && !noLauncherMode)
        {
            var preferred = settings.DefaultGame;
            return preferred is not null && GameLocator.IsSupportedDirectory(preferred.Directory)
                ? preferred.Directory : string.Empty;
        }

        // Explicit Steam and headless launches still resolve their game directory without
        // registering a game profile or changing the user's default.
        var directory = LaunchService.InstalledGameDirectory(launcherPath)
            ?? (GameLocator.IsSupportedDirectory(settings.GameDirectory) ? settings.GameDirectory : null)
            ?? (noLauncherMode ? GameLocator.Detect() : null);
        if (directory is not null) return directory;
        if (noLauncherMode) throw new InvalidOperationException(Strings.ThisFolderDoesNotContainGame);
        return string.Empty;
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

internal sealed record ExtensionInstallTarget(string? Directory, string Name, IReadOnlyList<ExtensionEntry> Entries);
