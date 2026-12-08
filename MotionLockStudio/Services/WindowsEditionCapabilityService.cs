using System.IO;
using Microsoft.Win32;

namespace MotionLockStudio.Services;

public sealed record WindowsEditionCapabilities(
    string EditionId,
    string FriendlyEditionName,
    string DisplayVersion,
    string BuildNumber,
    bool IsSupportedConsumerOrEnterpriseEdition,
    bool DesktopWallpaperSupported,
    bool ScreensaverSupported,
    bool StaticLockScreenSupported,
    bool ContinuousPinScreenVideoSupported,
    bool WindowsSandboxAvailable,
    bool HyperVAvailable,
    string Summary);

/// <summary>
/// Runtime Windows 11 edition &amp; capability detector supporting Home, Home Single Language,
/// Pro, Pro for Workstations, and Enterprise with one common x64 binary.
/// Never requires Hyper-V, Group Policy, or MDM for core desktop wallpaper functionality.
/// </summary>
public static class WindowsEditionCapabilityService
{
    public static WindowsEditionCapabilities Inspect(string? overrideEditionId = null)
    {
        string editionId = overrideEditionId ?? "Unknown";
        string productName = "Windows 11";
        string displayVersion = string.Empty;
        string buildNumber = Environment.OSVersion.Version.Build.ToString();

        if (overrideEditionId is null)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (key is not null)
                {
                    editionId = key.GetValue("EditionID")?.ToString() ?? editionId;
                    productName = key.GetValue("ProductName")?.ToString() ?? productName;
                    displayVersion = key.GetValue("DisplayVersion")?.ToString() ?? string.Empty;
                    buildNumber = key.GetValue("CurrentBuildNumber")?.ToString() ?? buildNumber;
                }
            }
            catch { }
        }

        string friendly = NormalizeEditionName(editionId, productName);
        bool isKnownEdition = editionId is "Core" or "CoreSingleLanguage" or "CoreN" or
            "Professional" or "ProfessionalN" or "ProfessionalWorkstation" or "Enterprise" or "EnterpriseN" or "Education";

        bool staticLock = WindowsLockScreenService.IsPersonalizationApiSupported();
        bool sandbox = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsSandbox.exe"));
        bool hyperV = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "vmms.exe"));

        string summary =
            $"{friendly} (EditionID={editionId}, {displayVersion} Build {buildNumber}) | " +
            $"DesktopWallpaper=Supported | Screensaver=Supported | StaticLockScreen={(staticLock ? "Supported" : "ManualExportOnly")} | " +
            $"ContinuousPinVideo=Unsupported (Windows OS isolation)";

        return new WindowsEditionCapabilities(
            editionId,
            friendly,
            displayVersion,
            buildNumber,
            isKnownEdition,
            DesktopWallpaperSupported: true,
            ScreensaverSupported: true,
            StaticLockScreenSupported: staticLock,
            ContinuousPinScreenVideoSupported: false,
            WindowsSandboxAvailable: sandbox,
            HyperVAvailable: hyperV,
            Summary: summary);
    }

    public static string NormalizeEditionName(string editionId, string fallbackProductName = "Windows 11") => editionId switch
    {
        "Core" => "Windows 11 Home",
        "CoreSingleLanguage" => "Windows 11 Home Single Language",
        "CoreN" => "Windows 11 Home N",
        "Professional" => "Windows 11 Pro",
        "ProfessionalN" => "Windows 11 Pro N",
        "ProfessionalWorkstation" => "Windows 11 Pro for Workstations",
        "Enterprise" => "Windows 11 Enterprise",
        "EnterpriseN" => "Windows 11 Enterprise N",
        "Education" => "Windows 11 Education",
        _ => fallbackProductName
    };
}
