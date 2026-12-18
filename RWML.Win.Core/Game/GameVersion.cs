using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Rwml.Win.Core.Game;

/// <summary>Reads the Rusted Warfare version for an installation.</summary>
public static partial class GameVersion
{
    [GeneratedRegex(@"\bGame Version:\s*(?<version>\d+(?:\.\d+)+(?:[A-Za-z]\d+)?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LastRunVersionPattern();

    public static string? Read(string directory)
    {
        var jar = Path.Combine(directory, GameLocator.JarName);
        if (!GameInstaller.IsRwmlJar(jar)
            && JarVersion.Read(jar) is { Length: > 0 } manifestVersion)
            return manifestVersion;

        if (ReadLastRun(directory, jar) is { } loggedVersion) return loggedVersion;

        var executable = GameLocator.PreferredExecutable(directory);
        if (executable is null) return null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(executable);
            if (!string.IsNullOrWhiteSpace(info.ProductVersion)) return info.ProductVersion;
            return string.IsNullOrWhiteSpace(info.FileVersion) ? null : info.FileVersion;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string? ReadLastRun(string directory, string jar)
    {
        var log = Path.Combine(directory, "lastrun.log");
        try
        {
            if (!File.Exists(log) || File.GetLastWriteTimeUtc(log) < File.GetLastWriteTimeUtc(jar))
                return null;

            using var stream = File.Open(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string? version = null;
            while (reader.ReadLine() is { } line)
            {
                var match = LastRunVersionPattern().Match(line);
                if (match.Success) version = match.Groups["version"].Value;
            }
            return version;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
