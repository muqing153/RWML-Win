using System.Globalization;
using System.Reflection;
using System.Text;
using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Localization;

/// <summary>
/// UTF-8 translations with English fallback and a persisted language preference, matching
/// RWML's <c>Messages</c>. Keys and text come from RWML's own bundles so both hosts read alike.
/// </summary>
public sealed class Messages
{
    private static readonly JavaProperties English = Load("en");
    private static readonly JavaProperties Chinese = Load("zh");

    private readonly string _preference;
    private string _language;

    public Messages(string dataDirectory)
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

    public CultureInfo Culture => _language == "system"
        ? CultureInfo.CurrentUICulture
        : CultureInfo.GetCultureInfo(_language);

    public string Text(string key, params object?[] arguments)
    {
        var value = Find(key);
        return arguments.Length == 0 ? value : Format(value, arguments);
    }

    public string Find(string key)
    {
        var language = Culture.TwoLetterISOLanguageName;
        if (language == "zh")
        {
            return Chinese.Get(key) ?? English.Get(key) ?? key;
        }

        return English.Get(key) ?? key;
    }

    public bool HasKey(string key) =>
        Chinese.Get(key) is not null || English.Get(key) is not null;

    /// <summary>Saves the preference before notifying listeners, like the JVM host.</summary>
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

    private static string Format(string value, object?[] arguments)
    {
        var builder = new StringBuilder(value);
        for (var index = 0; index < arguments.Length; index++)
        {
            builder.Replace("{" + index + "}", arguments[index]?.ToString() ?? string.Empty);
        }

        return builder.ToString();
    }

    private static JavaProperties Load(string language)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = "Rwml.Win.Core.Localization." + language + ".properties";
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing UI translations: " + name);
        return JavaProperties.Load(stream, Encoding.UTF8);
    }
}
