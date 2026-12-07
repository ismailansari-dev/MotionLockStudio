using System.IO;
using Windows.Storage;
using Windows.System.UserProfile;

namespace MotionLockStudio.Services;

public enum LockScreenApplyStatus
{
    AppliedProgrammatically,
    ExportedForManualSelection,
    Failed
}

public sealed record LockScreenCapabilityReport(
    bool IsPersonalizationApiSupported,
    bool HasPreviousBackup,
    string Summary);

public sealed record LockScreenApplyResult(
    LockScreenApplyStatus Status,
    string ImagePath,
    string Message,
    bool OpenedSettings);

/// <summary>
/// Configures the Windows 11 static Lock Screen background using documented WinRT APIs when supported,
/// backs up the previous image when accessible, or exports and opens Windows Settings > Personalization > Lock screen.
/// Note: Supported Windows APIs configure a static image only, not continuous video.
/// </summary>
public static class WindowsLockScreenService
{
    public static string PreviousBackupPath { get; } = Path.Combine(
        LockScreenFrameService.LockScreenFolder,
        "previous_lockscreen_backup.jpg");

    public static bool IsPersonalizationApiSupported()
    {
        try
        {
            return UserProfilePersonalizationSettings.IsSupported();
        }
        catch
        {
            return false;
        }
    }

    public static LockScreenCapabilityReport GetCapabilityReport()
    {
        bool supported = IsPersonalizationApiSupported();
        bool hasBackup = File.Exists(PreviousBackupPath);
        string summary = supported
            ? "Windows Personalization API reports static Lock Screen image support (no continuous video API)."
            : "Programmatic Lock Screen API is unavailable in this app context; manual Windows Settings selection is used.";
        return new LockScreenCapabilityReport(supported, hasBackup, summary);
    }

    public static async Task<bool> BackupCurrentLockScreenAsync()
    {
        try
        {
            using var stream = LockScreen.GetImageStream();
            if (stream is null) return false;

            var dir = Path.GetDirectoryName(PreviousBackupPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            using var netStream = stream.AsStreamForRead();
            using var fs = File.Create(PreviousBackupPath);
            await netStream.CopyToAsync(fs);
            return new FileInfo(PreviousBackupPath).Length > 0;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("LockScreen", $"Could not back up previous Lock Screen image: {ex.Message}");
            return false;
        }
    }

    public static Task<LockScreenApplyResult> RestorePreviousLockScreenAsync(bool openSettingsIfManual = true)
    {
        if (!File.Exists(PreviousBackupPath))
        {
            return Task.FromResult(new LockScreenApplyResult(
                LockScreenApplyStatus.Failed,
                PreviousBackupPath,
                "No previous Lock Screen image backup was found.",
                false));
        }

        return ApplyOrExportAsync(PreviousBackupPath, PreviousBackupPath, openSettingsIfManual);
    }

    public static async Task<LockScreenApplyResult> ApplyOrExportAsync(
        string sourceJpgPath,
        string exportJpgPath,
        bool openSettingsIfManual = true)
    {
        if (string.IsNullOrWhiteSpace(sourceJpgPath) || !File.Exists(sourceJpgPath))
        {
            return new LockScreenApplyResult(
                LockScreenApplyStatus.Failed,
                sourceJpgPath ?? string.Empty,
                "Extracted frame image was not found on disk.",
                false);
        }

        try
        {
            var fullSource = Path.GetFullPath(sourceJpgPath);
            var fullExport = Path.GetFullPath(exportJpgPath);
            var exportDir = Path.GetDirectoryName(fullExport);
            if (!string.IsNullOrEmpty(exportDir))
                Directory.CreateDirectory(exportDir);

            if (!string.Equals(fullSource, fullExport, StringComparison.OrdinalIgnoreCase))
                File.Copy(fullSource, fullExport, overwrite: true);

            if (IsPersonalizationApiSupported())
            {
                if (!string.Equals(fullSource, PreviousBackupPath, StringComparison.OrdinalIgnoreCase))
                    await BackupCurrentLockScreenAsync();

                try
                {
                    var file = await StorageFile.GetFileFromPathAsync(fullExport);
                    await LockScreen.SetImageFileAsync(file);

                    AppLogger.Info("LockScreen", $"Configured Windows static Lock Screen via WinRT LockScreen.SetImageFileAsync: '{fullExport}'.");
                    return new LockScreenApplyResult(
                        LockScreenApplyStatus.AppliedProgrammatically,
                        fullExport,
                        "Static Lock Screen image applied via Windows UserProfile LockScreen API.",
                        false);
                }
                catch (Exception apiEx)
                {
                    AppLogger.Warn("LockScreen",
                        $"WinRT LockScreen.SetImageFileAsync unavailable/rejected ({apiEx.GetType().Name}: {apiEx.Message}). Falling back to manual Settings workflow.");
                }
            }
            else
            {
                AppLogger.Info("LockScreen", "UserProfilePersonalizationSettings.IsSupported() returned false. Using manual Settings workflow.");
            }

            bool opened = false;
            if (openSettingsIfManual)
                opened = SystemSettingsLauncher.OpenLockScreenSettings(out _);

            return new LockScreenApplyResult(
                LockScreenApplyStatus.ExportedForManualSelection,
                fullExport,
                opened
                    ? $"Exported Smart Fill static lock-screen JPG to '{fullExport}' and opened Windows Lock Screen Settings. Select 'Picture' -> 'Browse photos' to apply it."
                    : $"Exported Smart Fill static lock-screen JPG to '{fullExport}'. Open Windows Settings > Personalization > Lock screen to select it.",
                opened);
        }
        catch (Exception ex)
        {
            AppLogger.Error("LockScreen", "Failed to export/apply lock screen image.", ex);
            return new LockScreenApplyResult(
                LockScreenApplyStatus.Failed,
                exportJpgPath,
                $"Lock screen export failed: {ex.Message}",
                false);
        }
    }
}
