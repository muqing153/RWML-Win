using System.Globalization;

namespace Rwml.Win.Launcher.Localization;

internal static class LauncherCulture
{
    private static readonly CultureInfo SystemCulture = CultureInfo.CurrentUICulture;

    public static void Apply(string preference)
    {
        var culture = SystemCulture;
        if (preference != "system")
        {
            try
            {
                culture = CultureInfo.GetCultureInfo(preference);
            }
            catch (CultureNotFoundException)
            {
                // An invalid persisted tag uses the Windows language.
            }
        }

        CultureInfo.CurrentUICulture = culture.TwoLetterISOLanguageName == "zh"
            ? CultureInfo.GetCultureInfo("zh-Hans")
            : culture;
    }
}
