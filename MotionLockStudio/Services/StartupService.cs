using Microsoft.Win32;

namespace MotionLockStudio.Services;

/// <summary>
/// Manages optional per-user Windows startup (HKCU Run key).
/// Disabled by default; never requires administrator privileges.
/// </summary>
public static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MotionLockStudio";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Startup", $"Unable to query HKCU Run key: {ex.Message}");
            return false;
        }
    }

    public static bool SetEnabled(bool enabled, out string message)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    message = "Could not determine application executable path.";
                    return false;
                }

                key.SetValue(ValueName, $"\"{exePath}\"");
                AppLogger.Info("Startup", "Enabled per-user Start with Windows (HKCU Run).");
                message = "Start with Windows enabled (per-user, no admin required).";
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                AppLogger.Info("Startup", "Disabled Start with Windows (HKCU Run).");
                message = "Start with Windows disabled.";
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Startup", "Failed to update Start with Windows setting.", ex);
            message = $"Unable to update startup registration: {ex.Message}";
            return false;
        }
    }
}
