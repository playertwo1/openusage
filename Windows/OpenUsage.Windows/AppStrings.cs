using System.Globalization;

namespace OpenUsage.Windows;

public static partial class AppStrings
{
    public const string PtBrCode = "pt-BR";
    public const string EnCode = "en";

    private static readonly CultureInfo PtBrCulture = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly CultureInfo EnCulture = CultureInfo.GetCultureInfo("en-US");

    public static IReadOnlyCollection<string> EnglishKeys => En.Keys;
    public static IReadOnlyCollection<string> PortugueseKeys => PtBr.Keys;

    public static string ResolveLanguage(AppLanguage preference, CultureInfo? systemUiCulture = null) => preference switch
    {
        AppLanguage.PtBr => PtBrCode,
        AppLanguage.En => EnCode,
        _ => IsPortugueseCulture(systemUiCulture ?? CultureInfo.CurrentUICulture) ? PtBrCode : EnCode
    };

    public static CultureInfo CultureFor(AppLanguage preference, CultureInfo? systemUiCulture = null)
        => ResolveLanguage(preference, systemUiCulture) == PtBrCode ? PtBrCulture : EnCulture;

    public static CultureInfo CultureFor(DisplayPreferences? display, CultureInfo? systemUiCulture = null)
        => CultureFor(display?.Language ?? AppLanguage.Auto, systemUiCulture);

    public static string Get(string key, DisplayPreferences? display = null, CultureInfo? systemUiCulture = null)
        => Get(key, display?.Language ?? AppLanguage.Auto, systemUiCulture);

    public static string Get(string key, AppLanguage preference, CultureInfo? systemUiCulture = null)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        var lang = ResolveLanguage(preference, systemUiCulture);
        if (lang == PtBrCode && PtBr.TryGetValue(key, out var pt) && !string.IsNullOrEmpty(pt))
            return pt;
        if (En.TryGetValue(key, out var en) && !string.IsNullOrEmpty(en))
            return en;
        return key;
    }

    public static string Format(string key, DisplayPreferences? display, params object[] args)
        => Format(key, display?.Language ?? AppLanguage.Auto, null, args);

    public static string Format(string key, AppLanguage preference, CultureInfo? systemUiCulture, params object[] args)
    {
        var template = Get(key, preference, systemUiCulture);
        var culture = CultureFor(preference, systemUiCulture);
        try { return string.Format(culture, template, args); }
        catch (FormatException) { return template; }
    }

    public static string LanguageOptionLabel(AppLanguage language, DisplayPreferences? display = null) => language switch
    {
        AppLanguage.Auto => Get("Language.Option.Auto", display),
        AppLanguage.PtBr => Get("Language.Option.PtBr", display),
        AppLanguage.En => Get("Language.Option.En", display),
        _ => language.ToString()
    };

    public static string RefreshIntervalOptionLabel(RefreshInterval interval, DisplayPreferences? display = null) => interval switch
    {
        RefreshInterval.Adaptive => Get("Settings.RefreshInterval.Adaptive", display),
        RefreshInterval.Manual => Get("Settings.RefreshInterval.Manual", display),
        RefreshInterval.OneMinute => Get("Settings.RefreshInterval.OneMinute", display),
        RefreshInterval.TwoMinutes => Get("Settings.RefreshInterval.TwoMinutes", display),
        RefreshInterval.FiveMinutes => Get("Settings.RefreshInterval.FiveMinutes", display),
        RefreshInterval.FifteenMinutes => Get("Settings.RefreshInterval.FifteenMinutes", display),
        RefreshInterval.ThirtyMinutes => Get("Settings.RefreshInterval.ThirtyMinutes", display),
        _ => interval.ToString()
    };

    public static string RefreshStatusText(DisplayPreferences? display = null, TimeSpan? effectiveInterval = null) => (display?.RefreshInterval ?? RefreshInterval.Adaptive) switch
    {
        RefreshInterval.Manual => Get("Status.RefreshManual", display),
        RefreshInterval.Adaptive => Format("Status.RefreshAdaptive", display, Math.Max(1, (int)Math.Round((effectiveInterval ?? AdaptiveRefreshPolicy.MaxInterval).TotalMinutes))),
        RefreshInterval.OneMinute => Get("Status.RefreshesEveryOneMinute", display),
        var interval => Format("Status.RefreshesEveryMinutes", display, (int)interval)
    };

    public static string MetricWindowLabel(string label, DisplayPreferences? display = null) => label switch
    {
        "Session" => Get("Alert.Window.Session", display),
        "Weekly" => Get("Alert.Window.Weekly", display),
        "Gemini 5h" => Get("Alert.Window.Gemini5h", display),
        "Gemini" => Get("Alert.Window.GeminiWeekly", display),
        "Claude 5h" => Get("Alert.Window.Claude5h", display),
        "Claude Weekly" => Get("Alert.Window.ClaudeWeekly", display),
        "Monthly" => Get("Alert.Window.Monthly", display),
        _ => label
    };

    private static bool IsPortugueseCulture(CultureInfo culture)
        => culture.TwoLetterISOLanguageName.Equals("pt", StringComparison.OrdinalIgnoreCase)
            || culture.Name.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
}
