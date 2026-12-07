using System.Diagnostics;
using System.IO;

namespace MotionLockStudio.Services;

/// <summary>
/// Launches supported built-in Windows settings pages and handles .scr export.
/// Never alters Windows security policy, LogonUI, or credential settings.
/// </summary>
public static class SystemSettingsLauncher
{
    public static bool OpenLockScreenSettings(out string error)
    {
        return TryShellStart("ms-settings:lockscreen", null, out error);
    }

    public static bool OpenScreenSaverSettings(out string error)
    {
        return TryShellStart("control.exe", "desk.cpl,,@screensaver", out error);
    }

    public static bool OpenFolder(string folderPath, out string error)
    {
        if (!Directory.Exists(folderPath))
            Directory.CreateDirectory(folderPath);
        return TryShellStart(folderPath, null, out error);
    }

    public static bool ExportScreensaverBinary(string destinationScrPath, out string message)
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                message = "Unable to locate the running MotionLockStudio executable.";
                return false;
            }

            if (string.Equals(Path.GetExtension(exePath), ".dll", StringComparison.OrdinalIgnoreCase))
            {
                message = "Running via 'dotnet'; publish or build the .exe first to export a standalone .scr file.";
                return false;
            }

            var dir = Path.GetDirectoryName(destinationScrPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.Copy(exePath, destinationScrPath, overwrite: true);
            AppLogger.Info("Screensaver", $"Exported .scr binary to '{destinationScrPath}'.");
            message = $"Exported screensaver binary to {destinationScrPath}";
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Screensaver", "Failed to export .scr binary.", ex);
            message = $"Failed to export .scr file: {ex.Message}";
            return false;
        }
    }

    private static bool TryShellStart(string fileName, string? arguments, out string error)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = true
            };
            Process.Start(psi);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("SystemLauncher", $"Failed to launch '{fileName} {arguments}'.", ex);
            error = ex.Message;
            return false;
        }
    }
}
