using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace MotionLockStudio.Services;

public static class ThemeService
{
    public static void ApplyTheme(string? themeMode)
    {
        bool useLight = themeMode switch
        {
            "Light" => true,
            "System" => IsWindowsLightThemeEnabled(),
            _ => false
        };

        var res = Application.Current?.Resources;
        if (res is null) return;

        if (useLight)
        {
            SetBrush(res, "BgCarbonBrush", "#F4F5F7");
            SetBrush(res, "BgSurfaceBrush", "#ECEEF2");
            SetBrush(res, "BgCardBrush", "#FFFFFF");
            SetBrush(res, "BorderSubtleBrush", "#D8DCE3");
            SetBrush(res, "NavActiveBgBrush", "#E2E6EE");
            SetBrush(res, "SecondaryBtnBgBrush", "#E5E7EB");
            SetBrush(res, "SecondaryBtnBorderBrush", "#CBD5E1");
            SetBrush(res, "TextPrimaryBrush", "#111827");
            SetBrush(res, "TextSecondaryBrush", "#4B5563");
            SetBrush(res, "TextMutedBrush", "#6B7280");
        }
        else
        {
            SetBrush(res, "BgCarbonBrush", "#111317");
            SetBrush(res, "BgSurfaceBrush", "#16191F");
            SetBrush(res, "BgCardBrush", "#1C2028");
            SetBrush(res, "BorderSubtleBrush", "#2A303C");
            SetBrush(res, "NavActiveBgBrush", "#232834");
            SetBrush(res, "SecondaryBtnBgBrush", "#242934");
            SetBrush(res, "SecondaryBtnBorderBrush", "#343B4B");
            SetBrush(res, "TextPrimaryBrush", "#F3F4F6");
            SetBrush(res, "TextSecondaryBrush", "#9CA3AF");
            SetBrush(res, "TextMutedBrush", "#6B7280");
        }
    }

    private static bool IsWindowsLightThemeEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        res[key] = new SolidColorBrush(color);
    }
}
