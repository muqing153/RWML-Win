using System.Globalization;
using System.Text.RegularExpressions;

namespace Rwml.Win.Core.Launch;

/// <summary>One coarse progress update emitted by RWML while it stages extensions.</summary>
public readonly record struct StagingProgress(int Percent, string Message);

/// <summary>
/// Parses the game's console output. RWML prints <c>[rwml] 34% Loading ...</c> from
/// <c>LauncherWindow.launch</c> and <c>[builtin] [ 34%] ...</c> from the built-in interface.
/// </summary>
public static partial class StagingProgressParser
{
    [GeneratedRegex(@"^\[rwml\]\s+(\d{1,3})%\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex RwmlProgress();

    [GeneratedRegex(@"^\[builtin\]\s+\[\s*(\d{1,3})%\]\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex BuiltinProgress();

    [GeneratedRegex(@"^Skipped\s+(\S+):\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Skipped();

    [GeneratedRegex(@"Extension preparation failed:\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex PreparationFailed();

    [GeneratedRegex(@"^\[rwml\]\s+!\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ReportedFailure();

    public static bool TryParse(string line, out StagingProgress progress)
    {
        var match = RwmlProgress().Match(line);
        if (!match.Success)
        {
            match = BuiltinProgress().Match(line);
        }

        if (!match.Success
            || !int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var percent))
        {
            progress = default;
            return false;
        }

        progress = new StagingProgress(Math.Clamp(percent, 0, 100), match.Groups[2].Value);
        return true;
    }

    /// <summary>Recognises failure lines RWML writes to stdout or stderr.</summary>
    public static bool TryFailure(string line, out string detail)
    {
        const string prefix = "[rwml] error:";
        if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            detail = line[prefix.Length..].Trim();
            return detail.Length > 0;
        }

        var skipped = Skipped().Match(line);
        if (skipped.Success)
        {
            detail = skipped.Groups[1].Value + ": " + skipped.Groups[2].Value;
            return true;
        }

        var preparation = PreparationFailed().Match(line);
        if (preparation.Success)
        {
            detail = "extension preparation failed: " + preparation.Groups[1].Value.Trim();
            return true;
        }

        var reported = ReportedFailure().Match(line);
        if (reported.Success)
        {
            detail = reported.Groups[1].Value.Trim();
            return detail.Length > 0;
        }

        detail = string.Empty;
        return false;
    }
}