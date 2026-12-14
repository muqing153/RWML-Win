using System.Globalization;
using System.IO;
using System.Text;

namespace Rwml.Win.Launcher.Localization;

/// <summary>Reads and saves the language setting shared with the Java game.</summary>
internal sealed class LanguagePreference
{
    private readonly string _preference;
    private string _language;

    public LanguagePreference(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _preference = Path.Combine(dataDirectory, "language.txt");
        _language = File.Exists(_preference)
            ? File.ReadAllText(_preference, Encoding.UTF8).Trim()
            : "system";
        if (_language.Length == 0)
        {
            _language = "system";
        }
    }

    public string Language => _language;

    public void SetLanguage(string tag)
    {
        if (tag is null)
        {
            throw new ArgumentException("Invalid language tag: null", nameof(tag));
        }

        if (tag != "system")
        {
            try
            {
                _ = CultureInfo.GetCultureInfo(tag);
            }
            catch (CultureNotFoundException invalid)
            {
                throw new ArgumentException("Invalid language tag: " + tag, invalid);
            }
        }

        if (tag == _language)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_preference)!);
        var temporary = Path.Combine(Path.GetDirectoryName(_preference)!,
            "language-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, tag, new UTF8Encoding(false));
            File.Move(temporary, _preference, overwrite: true);
            _language = tag;
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Language tags offered by the launcher, matching the desktop chooser.</summary>
    public static IReadOnlyList<(string Tag, string Name)> Choices { get; } = new[]
    {
        ("system", "System"),
        ("en", "English"),
        ("zh", "简体中文"),
    };

}
