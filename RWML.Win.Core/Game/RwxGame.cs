namespace Rwml.Win.Core.Game;

public static class RwxGame
{
    public const string Executable = "RWX.exe";
    public const string Engine = "rwml-engine.jar";

    public static bool IsDirectory(string directory) =>
        !string.IsNullOrWhiteSpace(directory) && File.Exists(Path.Combine(directory, Executable)) && !GameLocator.IsGameDirectory(directory);

    // Keep the engine beside the executable: RWML resolves data and extensions relative to its jar.
    internal static string Bootstrap(string directory) => Path.Combine(directory, "data", "rwml-rwx", "RwxMain.class");

    public static bool HasEngineNatives(string directory)
    {
        var natives = Path.Combine(directory, "app", "natives");
        return File.Exists(Path.Combine(natives, "lwjgl64.dll"))
            && File.Exists(Path.Combine(natives, "rocketConnector64.dll"));
    }

    internal static (string[] Libraries, bool NeedsBootstrap) ReadLayout(string directory)
    {
        var app = Path.Combine(directory, "app");
        Require(Path.Combine(directory, Executable));
        Require(Path.Combine(app, "RWX.cfg"));
        if (!HasEngineNatives(directory))
            throw new NotSupportedException("RWML requires lwjgl64.dll and rocketConnector64.dll in app/natives. Start RWX directly with RWX.exe.");
        Require(Path.Combine(app, "natives", "lwjgl64.dll"));
        Require(Path.Combine(app, "natives", "rocketConnector64.dll"));

        // Current jpackage builds load rocketConnector64 directly via java.library.path.
        var needsBootstrap = File.Exists(Path.Combine(directory, "RWXConnector.dll"));
        if (needsBootstrap)
        {
            foreach (var file in new[] { "RWXConnector.dll", "freetype.dll", "librocket64.dll" })
                Require(Path.Combine(directory, file));
        }

        const string prefix = @"app.classpath=$APPDIR\";
        var paths = File.ReadLines(Path.Combine(app, "RWX.cfg"))
            .Where(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(line => line[prefix.Length..].Trim())
            .Where(name => Path.GetFileName(name) == name && name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            .Select(name => Path.Combine(app, name)).ToArray();
        if (paths.Length == 0) throw new InvalidDataException("No RWX classpath in app/RWX.cfg.");
        foreach (var path in paths) Require(path);
        return (paths, needsBootstrap);

        static void Require(string path)
        {
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                throw new FileNotFoundException("Missing RWX file: " + path, path);
        }
    }

    internal static string PrepareBootstrap(string directory)
    {
        var path = Bootstrap(directory);
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        using var source = typeof(RwxGame).Assembly.GetManifestResourceStream("RwxMain.class")
            ?? throw new InvalidOperationException("Missing embedded RwxMain.class.");
        var staged = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = File.Create(staged)) source.CopyTo(output);
            File.Move(staged, path, overwrite: true);
        }
        finally { File.Delete(staged); }
        return folder;
    }
}
