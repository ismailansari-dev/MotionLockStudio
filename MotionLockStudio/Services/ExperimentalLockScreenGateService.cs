using System.IO;
using System.Text;
using MotionLockStudio.Models;
using MotionLockStudio.Services.Experimental;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace MotionLockStudio.Services;

public enum LockEngineGateStatus
{
    DisabledByDefault,
    BlockedUnsupportedBuild,
    BlockedMissingUiElements,
    BlockedCrashGuard,
    BlockedRequiresIsolatedVerification
}

public sealed record LockEngineCompatibilityReport(
    LockEngineGateStatus Status,
    bool CanActivate,
    string CurrentOsBuild,
    bool LockLogonImageFound,
    bool SwapLockLogonImageFound,
    string Summary);

/// <summary>
/// Clean-room compatibility gate and fail-safe controller for the experimental Video Lock Screen engine.
/// Never injects into LogonUI.exe or LockApp.exe and never modifies Windows authentication.
/// </summary>
public static class ExperimentalLockScreenGateService
{
    public static string CurrentOsBuildString() =>
        $"{Environment.OSVersion.Version.Build}";

    public static LockEngineCompatibilityReport EvaluateCompatibility(
        AppSettings settings,
        string? overrideOsBuild = null,
        bool? overrideLockImagePresent = null,
        bool? overrideSwapImagePresent = null)
    {
        var currentBuild = overrideOsBuild ?? CurrentOsBuildString();

        // Fail-safe: if OS build changed since last run, automatically disable experimental feature.
        if (settings.ExperimentalVideoLockEnabled &&
            !string.IsNullOrWhiteSpace(settings.ExperimentalLockLastOsBuild) &&
            !string.Equals(settings.ExperimentalLockLastOsBuild, currentBuild, StringComparison.OrdinalIgnoreCase))
        {
            settings.ExperimentalVideoLockEnabled = false;
            settings.ExperimentalLockLastFailure =
                $"Disabled automatically after OS build change ({settings.ExperimentalLockLastOsBuild} -> {currentBuild}).";
            AppLogger.Warn("ExperimentalLockGate", settings.ExperimentalLockLastFailure);
            return new LockEngineCompatibilityReport(
                LockEngineGateStatus.BlockedUnsupportedBuild,
                false,
                currentBuild,
                false,
                false,
                settings.ExperimentalLockLastFailure);
        }

        if (settings.ExperimentalLockCrashCount >= 2)
        {
            settings.ExperimentalVideoLockEnabled = false;
            var msg = "Disabled by crash guard after repeated initialization failures. Native lock screen preserved.";
            settings.ExperimentalLockLastFailure = msg;
            return new LockEngineCompatibilityReport(
                LockEngineGateStatus.BlockedCrashGuard,
                false,
                currentBuild,
                false,
                false,
                msg);
        }

        var (hasLockImg, hasSwapImg) = (overrideLockImagePresent, overrideSwapImagePresent) switch
        {
            (bool l, bool s) => (l, s),
            _ => ProbeLocalLogonImageMarkers()
        };

        // Reference implementation uses OR logic (LockLogonImage || SwapLockLogonImage);
        // only block for missing UI elements if NEITHER element marker is found.
        if (!hasLockImg && !hasSwapImg)
        {
            settings.ExperimentalVideoLockEnabled = false;
            var msg = $"Neither LockLogonImage nor SwapLockLogonImage was found in Windows.UI.Logon resources on build {currentBuild}.";
            settings.ExperimentalLockLastFailure = msg;
            return new LockEngineCompatibilityReport(
                LockEngineGateStatus.BlockedMissingUiElements,
                false,
                currentBuild,
                hasLockImg,
                hasSwapImg,
                msg);
        }

        return new LockEngineCompatibilityReport(
            LockEngineGateStatus.BlockedRequiresIsolatedVerification,
            false,
            currentBuild,
            hasLockImg,
            hasSwapImg,
            $"UI markers verified on build {currentBuild} (LockLogonImage={hasLockImg}, SwapLockLogonImage={hasSwapImg}). " +
            "Blocked on this primary machine: continuous video on the secure Lock Screen/PIN screen requires SYSTEM-level LogonUI integration, which is not activated without isolated 26H2 VM verification.");
    }

    public static void DisableAndRestoreNative(AppSettings settings)
    {
        settings.ExperimentalVideoLockEnabled = false;
        settings.ExperimentalLockCrashCount = 0;
        settings.ExperimentalLockLastFailure = null;
        SettingsStore.Save(settings);
        AppLogger.Info("ExperimentalLockGate", "Experimental Video Lock Screen disabled; native Windows Lock Screen preserved.");
    }

    public static bool ValidateVideoOrDisable(AppSettings settings)
    {
        var validation = VideoValidationService.Validate(settings.ExperimentalLockVideoPath);
        if (!validation.IsValid)
        {
            settings.ExperimentalVideoLockEnabled = false;
            settings.ExperimentalLockLastFailure = validation.ErrorMessage;
            return false;
        }
        return true;
    }

    public static void RecordDecoderFailure(AppSettings settings, string reason)
    {
        settings.ExperimentalLockCrashCount++;
        settings.ExperimentalVideoLockEnabled = false;
        settings.ExperimentalLockLastFailure = reason;
        AppLogger.Warn("ExperimentalLockGate", $"Decoder failure recorded (count={settings.ExperimentalLockCrashCount}): {reason}");
    }

    /// <summary>
    /// Non-invasive Media Foundation AV1-to-H.264 compatibility cache generator (720p or 1080p).
    /// Never modifies the user's original source video.
    /// </summary>
    public static Task<bool> PrepareCompatibleH264CacheAsync(
        string sourceVideoPath,
        string cacheMp4Path,
        CancellationToken ct = default) =>
        PrepareCompatibleH264CacheAsync(sourceVideoPath, cacheMp4Path, LockScreenRenderProfile.Profile720p, ct);

    public static async Task<bool> PrepareCompatibleH264CacheAsync(
        string sourceVideoPath,
        string cacheMp4Path,
        LockScreenRenderProfile renderProfile,
        CancellationToken ct = default)
    {
        var validation = VideoValidationService.Validate(sourceVideoPath);
        if (!validation.IsValid || validation.NormalizedPath is null)
            return false;

        var cacheDir = Path.GetDirectoryName(cacheMp4Path)
            ?? throw new InvalidOperationException("Cache path has no directory.");
        Directory.CreateDirectory(cacheDir);

        var src = await StorageFile.GetFileFromPathAsync(validation.NormalizedPath);
        var folder = await StorageFolder.GetFolderFromPathAsync(cacheDir);
        var dst = await folder.CreateFileAsync(Path.GetFileName(cacheMp4Path), CreationCollisionOption.ReplaceExisting);

        var quality = renderProfile switch
        {
            LockScreenRenderProfile.Profile1080p => VideoEncodingQuality.HD1080p,
            LockScreenRenderProfile.Profile4K => VideoEncodingQuality.Uhd2160p,
            _ => VideoEncodingQuality.HD720p
        };
        var profile = MediaEncodingProfile.CreateMp4(quality);
        profile.Audio = null; // Muted by default

        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        var prep = await transcoder.PrepareFileTranscodeAsync(src, dst, profile);
        if (!prep.CanTranscode)
            return false;

        await prep.TranscodeAsync().AsTask(ct);
        return File.Exists(cacheMp4Path) && new FileInfo(cacheMp4Path).Length > 0;
    }

    private static (bool LockLogonImage, bool SwapLockLogonImage) ProbeLocalLogonImageMarkers()
    {
        bool hasLock = false;
        bool hasSwap = false;

        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Windows.UI.Logon.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SystemResources", "Windows.UI.Logon.pri")
        };

        foreach (var path in candidates)
        {
            try
            {
                if (!File.Exists(path)) continue;
                var bytes = File.ReadAllBytes(path);
                var u16 = Encoding.Unicode.GetString(bytes);
                var asc = Encoding.ASCII.GetString(bytes);

                if (u16.Contains("LockLogonImage", StringComparison.Ordinal) ||
                    asc.Contains("LockLogonImage", StringComparison.Ordinal))
                    hasLock = true;

                if (u16.Contains("SwapLockLogonImage", StringComparison.Ordinal) ||
                    asc.Contains("SwapLockLogonImage", StringComparison.Ordinal))
                    hasSwap = true;
            }
            catch { }
        }

        return (hasLock, hasSwap);
    }
}
