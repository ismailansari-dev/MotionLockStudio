using System;
using System.Collections.Generic;

namespace MotionLockStudio.Services;

/// <summary>
/// Lightweight runtime localization service supporting English ("en") and Hindi ("hi").
/// Technical identifiers, codecs, file paths, and diagnostic logs remain untranslated.
/// </summary>
public static class LocalizationService
{
    public const string English = "en";
    public const string Hindi = "hi";

    private static readonly IReadOnlyDictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Nav.Home"] = "Home",
        ["Nav.LockScreen"] = "Lock Screen",
        ["Nav.Desktop"] = "Desktop Wallpaper",
        ["Nav.Screensaver"] = "Screensaver",
        ["Nav.Library"] = "My Library",
        ["Nav.Diagnostics"] = "Diagnostics",
        ["Nav.Benchmark"] = "Benchmark",
        ["Nav.Settings"] = "Settings",
        ["Action.ExitApp"] = "Exit MotionLock Studio",
        ["Action.RunDiagnostics"] = "Run Diagnostics",
        ["Action.ExportSupportBundle"] = "Export Support Bundle",
        ["Action.ImportFolder"] = "Import Folder",
        ["Action.ShowOnboarding"] = "Show First-Run Guide",
        ["Settings.Title"] = "Settings",
        ["Settings.Subtitle"] = "Appearance, scaling, language, startup, and library storage.",
        ["Settings.Language"] = "Language",
        ["Settings.Theme"] = "Theme",
        ["Settings.DefaultScaling"] = "Default scaling",
        ["Settings.Startup"] = "Startup with Windows",
        ["Settings.HardwareAccel"] = "Use hardware-accelerated video decoding (LibVLC)",
        ["Settings.AdaptiveEngine"] = "MotionLock Adaptive Engine",
        ["Settings.AllowFallback"] = "Allow safe fallback backdrop if Explorer WorkerW is unavailable",
        ["Settings.LibraryStorage"] = "Library storage location",
        ["Settings.AppVersion"] = "Application version",
        ["Diagnostics.Title"] = "Production Diagnostics",
        ["Diagnostics.Subtitle"] = "Privacy-preserving local inspection of OS, GPU, decoders, monitors, and Adaptive Engine (no telemetry upload or personal paths).",
        ["Status.Ready"] = "Ready",
        ["Onboarding.Title"] = "Welcome to MotionLock Studio",
        ["Onboarding.Dismiss"] = "Got it, don't show again",
        ["Error.DesktopSafe"] = "Your Windows desktop remains safe. Use Stop Wallpaper or Restore Previous Wallpaper to recover."
    };

    private static readonly IReadOnlyDictionary<string, string> Hi = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Nav.Home"] = "होम",
        ["Nav.LockScreen"] = "लॉक स्क्रीन",
        ["Nav.Desktop"] = "डेस्कटॉप वॉलपेपर",
        ["Nav.Screensaver"] = "स्क्रीनसेवर",
        ["Nav.Library"] = "मेरी लाइब्रेरी",
        ["Nav.Diagnostics"] = "डायग्नोस्टिक्स",
        ["Nav.Benchmark"] = "बेंचमार्क",
        ["Nav.Settings"] = "सेटिंग्स",
        ["Action.ExitApp"] = "MotionLock Studio बंद करें",
        ["Action.RunDiagnostics"] = "डायग्नोस्टिक्स चलाएँ",
        ["Action.ExportSupportBundle"] = "सपोर्ट बंडल निर्यात करें",
        ["Action.ImportFolder"] = "फ़ोल्डर आयात करें",
        ["Action.ShowOnboarding"] = "प्रारंभिक गाइड दिखाएँ",
        ["Settings.Title"] = "सेटिंग्स",
        ["Settings.Subtitle"] = "रूप, स्केलिंग, भाषा, स्टार्टअप और लाइब्रेरी स्टोरेज।",
        ["Settings.Language"] = "भाषा (Language)",
        ["Settings.Theme"] = "थीम",
        ["Settings.DefaultScaling"] = "डिफ़ॉल्ट स्केलिंग",
        ["Settings.Startup"] = "Windows के साथ शुरू करें",
        ["Settings.HardwareAccel"] = "हार्डवेयर-त्वरित वीडियो डिकोडिंग का उपयोग करें (LibVLC)",
        ["Settings.AdaptiveEngine"] = "MotionLock अडैप्टिव इंजन",
        ["Settings.AllowFallback"] = "Explorer WorkerW अनुपलब्ध होने पर सुरक्षित फ़ॉलबैक की अनुमति दें",
        ["Settings.LibraryStorage"] = "लाइब्रेरी संग्रहण स्थान",
        ["Settings.AppVersion"] = "एप्लिकेशन संस्करण",
        ["Diagnostics.Title"] = "प्रोडक्शन डायग्नोस्टिक्स",
        ["Diagnostics.Subtitle"] = "OS, GPU, डिकोडर, मॉनिटर और अडैप्टिव इंजन का गोपनीयता-सुरक्षित स्थानीय निरीक्षण।",
        ["Status.Ready"] = "तैयार",
        ["Onboarding.Title"] = "MotionLock Studio में आपका स्वागत है",
        ["Onboarding.Dismiss"] = "समझ गया, दोबारा न दिखाएँ",
        ["Error.DesktopSafe"] = "आपका Windows डेस्कटॉप सुरक्षित है। पुनर्प्राप्ति के लिए वॉलपेपर रोकें या पिछला वॉलपेपर पुनर्स्थापित करें।"
    };

    public static string NormalizeLanguage(string? languageCode) =>
        string.Equals(languageCode?.Trim(), Hindi, StringComparison.OrdinalIgnoreCase) ? Hindi : English;

    public static string Get(string? languageCode, string key)
    {
        var lang = NormalizeLanguage(languageCode);
        var dict = lang == Hindi ? Hi : En;
        if (dict.TryGetValue(key, out var val))
            return val;
        return En.TryGetValue(key, out var fallback) ? fallback : key;
    }

    public static IReadOnlyList<string> SupportedLanguages { get; } = new[] { English, Hindi };
}
