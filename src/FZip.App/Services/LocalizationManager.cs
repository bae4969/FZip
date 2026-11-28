using System.Windows;

namespace FZip.App.Services;

public static class LocalizationManager
{
    private static ResourceDictionary? _currentLangDict;
    public static string CurrentLanguage { get; private set; } = "ko";

    public static void ApplyLanguage(string langCode)
    {
        var normalized = langCode.Equals("en", StringComparison.OrdinalIgnoreCase) ? "en" : "ko";
        CurrentLanguage = normalized;

        var uri = new Uri($"Resources/Strings.{normalized}.xaml", UriKind.Relative);
        var dict = new ResourceDictionary { Source = uri };

        var merged = Application.Current.Resources.MergedDictionaries;
        if (_currentLangDict != null)
            merged.Remove(_currentLangDict);

        merged.Add(dict);
        _currentLangDict = dict;
    }

    public static string Get(string key, string fallback = "")
    {
        if (Application.Current?.TryFindResource(key) is string s)
            return s;
        return string.IsNullOrEmpty(fallback) ? key : fallback;
    }
}
