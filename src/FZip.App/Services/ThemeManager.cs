using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FZip.Core.Models;
using Microsoft.Win32;

namespace FZip.App.Services;

public static class ThemeManager
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private static ResourceDictionary? _currentThemeDict;
    public static bool IsDarkActive { get; private set; } = true;

    public static void ApplyTheme(ThemePreference preference)
    {
        bool useDark = preference switch
        {
            ThemePreference.Dark => true,
            ThemePreference.Light => false,
            _ => IsWindowsDarkMode()
        };

        IsDarkActive = useDark;
        var uri = new Uri(useDark ? "Resources/ThemeDark.xaml" : "Resources/ThemeLight.xaml", UriKind.Relative);
        var dict = new ResourceDictionary { Source = uri };

        var merged = Application.Current.Resources.MergedDictionaries;
        if (_currentThemeDict != null)
            merged.Remove(_currentThemeDict);

        merged.Insert(0, dict);
        _currentThemeDict = dict;

        foreach (Window win in Application.Current.Windows)
            ApplyWindowTitleBar(win, useDark);
    }

    public static void ApplyWindowTitleBar(Window window, bool? darkOverride = null)
    {
        var dark = darkOverride ?? IsDarkActive;
        void Apply()
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int value = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
        }

        if (window.IsLoaded)
            Apply();
        else
            window.SourceInitialized += (_, _) => Apply();
    }

    private static bool IsWindowsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v)
                return v == 0;
        }
        catch { }
        return true;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
