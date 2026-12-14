using System.Globalization;
using Rwml.Win.Core.Localization;

namespace Rwml.Win.Launcher.Services;

/// <summary>
/// Wrapper-only labels. Strings that also exist in RWML's bundles are read through
/// <see cref="Messages"/> so the launcher and the game name things identically.
/// </summary>
public sealed class UiText
{
    private readonly Messages _messages;

    public UiText(Messages messages) => _messages = messages;

    public Messages Messages => _messages;

    public bool Chinese => _messages.Culture.TwoLetterISOLanguageName == "zh";

    public string T(string english, string chinese) => Chinese ? chinese : english;

    public string M(string key) => _messages.Text(key);

    public string F(string key, params object?[] arguments) => _messages.Text(key, arguments);

    public string LanguageName(string tag) => tag switch
    {
        "system" => T("System default", "系统默认"),
        "zh" => "简体中文",
        "en" => "English",
        _ => tag,
    };

    public string FormatSize(long bytes)
    {
        if (bytes <= 0)
        {
            return "—";
        }

        string[] units = { "B", "KiB", "MiB", "GiB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(unit == 0 ? "0" : "0.0", CultureInfo.CurrentCulture)
            + " " + units[unit];
    }
}
