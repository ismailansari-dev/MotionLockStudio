using System.IO;
using MotionLockStudio.Models;

namespace MotionLockStudio.Services;

public enum AdaptiveProfileKind
{
    Auto,
    Quality,
    Balanced,
    PowerSaver,
    Manual
}

public sealed record AdaptiveEvaluation(
    AdaptiveProfileKind Profile,
    bool HardwareDecodeSupported,
    bool UseHardwareDecode,
    int TargetFpsCap,
    bool ShouldPauseDecoding,
    bool QualityReduced,
    string Reason,
    string? UserNotice);

/// <summary>
/// MotionLock Adaptive Engine: selects safe decoder settings based on hardware capabilities,
/// monitors frame pacing, pauses decoding when playback is paused, and recovers from decoder failures
/// while always informing the user when quality or decode mode changes.
/// </summary>
public sealed class MotionLockAdaptiveEngine
{
    private int _consecutiveDecoderFailures;
    private bool _forcedSoftwareFallback;
    private string? _activeMediaPath;

    public bool IsSoftwareFallbackActive => _forcedSoftwareFallback;
    public int ConsecutiveDecoderFailures => _consecutiveDecoderFailures;
    public string? ActiveMediaPath => _activeMediaPath;

    public static AdaptiveProfileKind ParseProfile(string? value) => value switch
    {
        "Quality" => AdaptiveProfileKind.Quality,
        "Balanced" => AdaptiveProfileKind.Balanced,
        "PowerSaver" => AdaptiveProfileKind.PowerSaver,
        "Manual" => AdaptiveProfileKind.Manual,
        _ => AdaptiveProfileKind.Auto
    };

    public static bool DetectHardwareDecodeSupport(out string reason)
    {
        var diag = DisplayCapabilityDiagnostics.Inspect();
        bool hasDecoderDll = File.Exists(Path.Combine(AppContext.BaseDirectory, "MotionLockDecoder.dll"));
        if (!diag.HasRealDisplayAdapter)
        {
            reason = $"No hardware GPU adapter detected ({diag.DisplayAdapterName}); software decoding is safer.";
            return false;
        }

        reason = hasDecoderDll
            ? $"Hardware decode supported on {diag.DisplayAdapterName} (MotionLockDecoder.dll + LibVLC DXVA/D3D11)."
            : $"Hardware decode supported on {diag.DisplayAdapterName} (LibVLC DXVA/D3D11).";
        return true;
    }

    public AdaptiveEvaluation Evaluate(
        AppSettings settings,
        bool isPaused,
        double observedFps = 0,
        double avgFrameIntervalMs = 0,
        long droppedFrames = 0)
    {
        var profile = settings.AdaptiveManualOverride
            ? AdaptiveProfileKind.Manual
            : ParseProfile(settings.AdaptiveProfile);

        bool hwSupported = DetectHardwareDecodeSupport(out var hwReason);

        if (isPaused)
        {
            return new AdaptiveEvaluation(
                profile,
                hwSupported,
                UseHardwareDecode: false,
                TargetFpsCap: 0,
                ShouldPauseDecoding: true,
                QualityReduced: false,
                Reason: "Playback is paused; decoding suspended to eliminate unnecessary CPU/GPU usage.",
                UserNotice: null);
        }

        if (profile == AdaptiveProfileKind.Manual)
        {
            int manualCap = settings.HardwareAcceleration && !_forcedSoftwareFallback ? 60 : 30;
            return new AdaptiveEvaluation(
                AdaptiveProfileKind.Manual,
                hwSupported,
                UseHardwareDecode: settings.HardwareAcceleration && !_forcedSoftwareFallback,
                TargetFpsCap: manualCap,
                ShouldPauseDecoding: false,
                QualityReduced: _forcedSoftwareFallback,
                Reason: _forcedSoftwareFallback
                    ? "Manual override active, but repeated decoder errors triggered safe software fallback."
                    : $"Manual override active (HardwareAcceleration={settings.HardwareAcceleration}).",
                UserNotice: _forcedSoftwareFallback
                    ? "Adaptive Engine switched to software decoding after repeated hardware decoder failures."
                    : null);
        }

        if (_forcedSoftwareFallback)
        {
            return new AdaptiveEvaluation(
                profile,
                hwSupported,
                UseHardwareDecode: false,
                TargetFpsCap: 30,
                ShouldPauseDecoding: false,
                QualityReduced: true,
                Reason: "Recovered from repeated decoder failures using software decoding at 30 FPS cap.",
                UserNotice: "Decoder recovery active: switched to software decoding (30 FPS cap) to maintain stability.");
        }

        bool useHw = hwSupported && settings.HardwareAcceleration;
        int fpsCap = profile switch
        {
            AdaptiveProfileKind.Quality => 60,
            AdaptiveProfileKind.Balanced => 30,
            AdaptiveProfileKind.PowerSaver => 24,
            _ => useHw ? 60 : 30
        };

        bool qualityReduced = false;
        string? notice = null;

        // Monitor actual frame pacing if playback metrics are provided.
        if (observedFps > 0 && (droppedFrames >= 15 || avgFrameIntervalMs > 55.0) && profile == AdaptiveProfileKind.Auto)
        {
            fpsCap = 30;
            qualityReduced = true;
            notice = $"Frame pacing degraded ({observedFps:F1} FPS, {avgFrameIntervalMs:F1} ms avg, {droppedFrames} drops). Adaptive Engine capped target rate to 30 FPS.";
        }
        else if (profile == AdaptiveProfileKind.PowerSaver)
        {
            qualityReduced = true;
            notice = "Power Saver profile active: target frame rate capped at 24 FPS.";
        }

        return new AdaptiveEvaluation(
            profile,
            hwSupported,
            useHw,
            fpsCap,
            ShouldPauseDecoding: false,
            QualityReduced: qualityReduced,
            Reason: hwReason,
            UserNotice: notice);
    }

    public AdaptiveEvaluation RecordDecoderFailure(AppSettings settings)
    {
        _consecutiveDecoderFailures++;
        if (_consecutiveDecoderFailures >= 2 && !_forcedSoftwareFallback)
        {
            _forcedSoftwareFallback = true;
            AppLogger.Warn("AdaptiveEngine", "Repeated decoder failures detected; engaging software decode fallback.");
        }
        return Evaluate(settings, isPaused: false);
    }

    public void BeginMedia(string? mediaPath)
    {
        string? normalized = string.IsNullOrWhiteSpace(mediaPath)
            ? null
            : Path.GetFullPath(mediaPath.Trim());

        if (!string.Equals(_activeMediaPath, normalized, StringComparison.OrdinalIgnoreCase))
        {
            _activeMediaPath = normalized;
            ResetFailures();
        }
    }

    public static IReadOnlyList<string> BuildLibVlcMediaOptions(AdaptiveEvaluation eval)
    {
        var opts = new List<string>
        {
            eval.UseHardwareDecode ? ":avcodec-hw=any" : ":avcodec-hw=none"
        };

        if (eval.Profile == AdaptiveProfileKind.PowerSaver)
        {
            opts.Add(":avcodec-skiploopfilter=4");
            opts.Add(":avcodec-threads=2");
            opts.Add(":drop-late-frames");
            opts.Add(":skip-frames");
        }
        else if (eval.Profile == AdaptiveProfileKind.Balanced || eval.TargetFpsCap <= 30)
        {
            opts.Add(":avcodec-threads=4");
            opts.Add(":drop-late-frames");
            opts.Add(":skip-frames");
        }

        return opts;
    }

    public void ResetFailures()
    {
        _consecutiveDecoderFailures = 0;
        _forcedSoftwareFallback = false;
    }
}
