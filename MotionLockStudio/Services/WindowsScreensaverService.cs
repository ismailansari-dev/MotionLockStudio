using System.IO;
using Microsoft.Win32;

namespace MotionLockStudio.Services;

public sealed record WindowsScreensaverStatus(
    bool IsRegistered,
    bool IsActive,
    string? RegisteredPath,
    int TimeoutSeconds,
    bool PasswordOnResume);

public sealed record ScreensaverMediaValidationResult(
    bool IsValid,
    bool IsPhoto,
    string? NormalizedPath,
    string Message);

/// <summary>
/// Manages per-user Windows Screen Saver (.scr) registration in HKCU\Control Panel\Desktop.
/// Never requires administrator privileges and never modifies password-on-resume (ScreenSaverIsSecure) or authentication policy.
/// </summary>
public static class WindowsScreensaverService
{
    public const string DefaultDesktopRegistrySubKey = @"Control Panel\Desktop";
    private const uint SPI_SETSCREENSAVEACTIVE = 0x0011;
    private const uint SPIF_UPDATEINIFILE = 0x0001;
    private const uint SPIF_SENDCHANGE = 0x0002;

    public static ScreensaverMediaValidationResult ValidateMediaForScreensaver(string? mediaPath)
    {
        if (string.IsNullOrWhiteSpace(mediaPath))
        {
            return new ScreensaverMediaValidationResult(
                false,
                false,
                null,
                "No screensaver photo or video is configured. Select a media item in the Screensaver tab.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(mediaPath);
        }
        catch (Exception ex)
        {
            return new ScreensaverMediaValidationResult(false, false, null, $"Invalid screensaver media path: {ex.Message}");
        }

        if (!File.Exists(fullPath))
        {
            return new ScreensaverMediaValidationResult(
                false,
                false,
                null,
                $"Configured screensaver media file does not exist: '{Path.GetFileName(fullPath)}'.");
        }

        if (MediaLibraryService.IsPhotoFile(fullPath))
        {
            return new ScreensaverMediaValidationResult(true, true, fullPath, "Valid photo configured for screensaver.");
        }

        if (!MediaLibraryService.IsVideoFile(fullPath))
        {
            return new ScreensaverMediaValidationResult(
                false,
                false,
                null,
                $"Unsupported screensaver file format '{Path.GetExtension(fullPath)}'. Select a supported photo or video.");
        }

        var videoValidation = VideoValidationService.Validate(fullPath);
        if (!videoValidation.IsValid || string.IsNullOrWhiteSpace(videoValidation.NormalizedPath))
        {
            return new ScreensaverMediaValidationResult(false, false, null, videoValidation.ErrorMessage);
        }

        return new ScreensaverMediaValidationResult(true, false, videoValidation.NormalizedPath, "Valid video configured for screensaver.");
    }

    public static string? ResolveInstalledOrSiblingScrPath(string? processPathOverride = null)
    {
        var procPath = processPathOverride ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(procPath))
            return null;

        var dir = Path.GetDirectoryName(procPath);
        if (string.IsNullOrWhiteSpace(dir))
            return null;

        if (string.Equals(Path.GetExtension(procPath), ".scr", StringComparison.OrdinalIgnoreCase) && File.Exists(procPath))
            return procPath;

        var scrPath = Path.Combine(dir, "MotionLockStudio.scr");
        var exePath = Path.Combine(dir, "MotionLockStudio.exe");

        if (File.Exists(exePath))
        {
            bool needsSync = !File.Exists(scrPath);
            if (!needsSync)
            {
                var exeInfo = new FileInfo(exePath);
                var scrInfo = new FileInfo(scrPath);
                needsSync = exeInfo.Length != scrInfo.Length || exeInfo.LastWriteTimeUtc > scrInfo.LastWriteTimeUtc;
            }

            if (needsSync)
            {
                try
                {
                    File.Copy(exePath, scrPath, overwrite: true);
                    AppLogger.Info("Screensaver", $"Synchronized .scr binary from executable ({new FileInfo(scrPath).Length} bytes).");
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("Screensaver", $"Failed to synchronize '{scrPath}' from '{exePath}': {ex.Message}");
                }
            }
        }

        return File.Exists(scrPath) ? scrPath : null;
    }

    public static bool RegisterAsWindowsScreensaver(
        string scrPath,
        out string message,
        string registrySubKey = DefaultDesktopRegistrySubKey)
    {
        if (string.IsNullOrWhiteSpace(scrPath) || !File.Exists(scrPath))
        {
            message = "MotionLockStudio.scr could not be found on disk.";
            return false;
        }

        if (!string.Equals(Path.GetExtension(scrPath), ".scr", StringComparison.OrdinalIgnoreCase))
        {
            message = "Screensaver target must be a .scr file.";
            return false;
        }

        try
        {
            var fullScrPath = Path.GetFullPath(scrPath);
            using var key = Registry.CurrentUser.CreateSubKey(registrySubKey, writable: true);
            if (key is null)
            {
                message = @"Could not open HKCU\Control Panel\Desktop.";
                return false;
            }

            key.SetValue("SCRNSAVE.EXE", fullScrPath, RegistryValueKind.String);
            key.SetValue("ScreenSaveActive", "1", RegistryValueKind.String);

            if (string.Equals(registrySubKey, DefaultDesktopRegistrySubKey, StringComparison.OrdinalIgnoreCase))
            {
                NativeMethods.SystemParametersInfo(
                    SPI_SETSCREENSAVEACTIVE,
                    1,
                    IntPtr.Zero,
                    SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            }

            AppLogger.Info("Screensaver", $"Registered per-user Windows screensaver in HKCU\\{registrySubKey}: SCRNSAVE.EXE='{fullScrPath}'.");
            message = $"Registered '{Path.GetFileName(fullScrPath)}' as active Windows screensaver.";
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Screensaver", "Failed to register Windows screensaver in HKCU.", ex);
            message = $"Failed to register Windows screensaver: {ex.Message}";
            return false;
        }
    }

    public static WindowsScreensaverStatus GetRegistrationStatus(
        string? expectedScrPath = null,
        string registrySubKey = DefaultDesktopRegistrySubKey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(registrySubKey, writable: false);
            var scrExe = key?.GetValue("SCRNSAVE.EXE") as string;
            var activeRaw = key?.GetValue("ScreenSaveActive")?.ToString();
            var timeoutRaw = key?.GetValue("ScreenSaveTimeOut")?.ToString();
            var secureRaw = key?.GetValue("ScreenSaverIsSecure")?.ToString();

            bool isActive = string.Equals(activeRaw, "1", StringComparison.Ordinal);
            int timeout = int.TryParse(timeoutRaw, out var t) ? t : 0;
            bool isSecure = string.Equals(secureRaw, "1", StringComparison.Ordinal);

            bool isRegistered = !string.IsNullOrWhiteSpace(scrExe) &&
                                File.Exists(scrExe) &&
                                (string.IsNullOrWhiteSpace(expectedScrPath)
                                    ? Path.GetFileName(scrExe).Equals("MotionLockStudio.scr", StringComparison.OrdinalIgnoreCase)
                                    : string.Equals(Path.GetFullPath(scrExe), Path.GetFullPath(expectedScrPath), StringComparison.OrdinalIgnoreCase));

            return new WindowsScreensaverStatus(isRegistered, isActive, scrExe, timeout, isSecure);
        }
        catch
        {
            return new WindowsScreensaverStatus(false, false, null, 0, false);
        }
    }
}
