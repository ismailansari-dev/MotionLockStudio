namespace MotionLockStudio.Models;

public sealed class AppSettings
{
    public string? VideoPath { get; set; }
    public List<string> RecentVideos { get; set; } = new();
    public bool Muted { get; set; } = true;
    public int DesktopVolume { get; set; } = 0; // 0-100; muted by default
    public bool Loop { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool AllowDesktopFallback { get; set; } = true;
    public string VideoStretchMode { get; set; } = "SmartFill";
    public bool HardwareAcceleration { get; set; } = true;
    public string AdaptiveProfile { get; set; } = "Auto"; // Auto, Quality, Balanced, PowerSaver, Manual
    public bool AdaptiveManualOverride { get; set; } = false;
    public bool HasCompletedOnboarding { get; set; } = false;

    // Minimal UI & Companion Settings
    public string ThemeMode { get; set; } = "Dark"; // Dark, Light, System
    public string Language { get; set; } = "en"; // en, hi
    public string? DesktopWallpaperPath { get; set; }
    public string DesktopMonitorMode { get; set; } = "Primary"; // Primary, AllMonitors, PerMonitor
    public List<MonitorWallpaperConfig> MonitorConfigs { get; set; } = new();
    public string? LockScreenImagePath { get; set; }
    public string? ScreensaverMediaPath { get; set; }
    public bool ScreensaverMuted { get; set; } = true;

    // Rotation Settings
    public bool RotationEnabled { get; set; } = false;
    public bool AutoResumeRotationOnStartup { get; set; } = false;
    public string? ActivePlaylistId { get; set; }
    public string RotationOrder { get; set; } = "Sequential"; // Sequential, Shuffle
    public int RotationIntervalMinutes { get; set; } = 15;
    public List<string> RotationPlaylistIds { get; set; } = new();

    // Experimental Video Lock Screen (OFF by default; gated on isolated OS verification)
    public bool ExperimentalVideoLockEnabled { get; set; } = false;
    public string? ExperimentalLockVideoPath { get; set; }
    public int ExperimentalLockRenderWidth { get; set; } = 1280;
    public int ExperimentalLockMaxFps { get; set; } = 30;
    public bool ExperimentalLockHardwareDecode { get; set; } = false;
    public int ExperimentalLockDimPercent { get; set; } = 15;
    public bool ExperimentalLockBatterySaver { get; set; } = true;
    public bool ExperimentalLockContinueOnPinScreen { get; set; } = false;
    public int ExperimentalLockCrashCount { get; set; } = 0;
    public string? ExperimentalLockLastOsBuild { get; set; }
    public string? ExperimentalLockLastFailure { get; set; }
    public bool SyncLockScreenOnSessionLock { get; set; } = true;
}
