using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MotionLockStudio.Models;

namespace MotionLockStudio.Services;

public enum DiagnosticStatus
{
    PASS,
    WARNING,
    FAIL
}

public sealed record DiagnosticCheckItem(
    string Category,
    string Name,
    DiagnosticStatus Status,
    string Detail);

public sealed record ProductionDiagnosticsReport(
    DateTimeOffset TimestampUtc,
    string ApplicationVersion,
    string OsDescription,
    string OsArchitecture,
    bool Is64BitProcess,
    string GpuAdapterName,
    string GpuDriverVersion,
    string DecoderCapabilities,
    string MonitorTopology,
    string DesktopSessionSummary,
    string WallpaperRenderingStatus,
    string HardwareDecodingMode,
    double ActualFps,
    long DroppedFrames,
    double ProcessCpuSeconds,
    double WorkingSetMb,
    IReadOnlyList<string> RecentPlaybackErrors,
    DiagnosticStatus OverallStatus,
    IReadOnlyList<DiagnosticCheckItem> Checks);

/// <summary>
/// Privacy-preserving local diagnostics engine.
/// Collects system, GPU, decoder, monitor, and playback telemetry strictly locally with zero network upload
/// and zero personal file paths or user media contents in exported reports.
/// </summary>
public static class ProductionDiagnosticsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DiagnosticsDirectory { get; } = Path.Combine(
        SettingsStore.SettingsFolder, "diagnostics");

    public static ProductionDiagnosticsReport Collect(
        AppSettings settings,
        MotionLockAdaptiveEngine adaptiveEngine,
        string wallpaperStatus = "Idle",
        double actualFps = 0,
        long droppedFrames = 0,
        IProgress<string>? progress = null,
        bool isWallpaperPlaying = false,
        bool isHardwareDecodeActuallyActive = false,
        int activePlaybackWindowCount = 0)
    {
        progress?.Report("Inspecting OS, Windows edition & display session...");
        var dispDiag = DisplayCapabilityDiagnostics.Inspect();
        var editionCaps = WindowsEditionCapabilityService.Inspect();
        var (gpuName, gpuDriver) = QueryGpuDriverInfo(dispDiag.DisplayAdapterName);

        progress?.Report("Inspecting video decoder capabilities...");
        bool hasNativeDecoder = File.Exists(Path.Combine(AppContext.BaseDirectory, "MotionLockDecoder.dll"));
        bool hasLibVlc = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64"))
            || File.Exists(Path.Combine(AppContext.BaseDirectory, "libvlc.dll"));
        string activationState = !isWallpaperPlaying
            ? "Inactive (Wallpaper Idle)"
            : $"Active (RuntimeHW={VlcEngineService.HardwareDecodeState}, Decoder={VlcEngineService.SelectedDecoderName}, Vout={VlcEngineService.SelectedVoutName})";
        string decoderCaps = $"Available: MotionLockDecoder.dll={(hasNativeDecoder ? "Yes" : "No")}, LibVLC={(hasLibVlc ? "Yes" : "NuGet/Runtime")} | Runtime: {activationState}";

        progress?.Report("Inspecting active monitor topology...");
        var monitors = MonitorManagerService.GetMonitors();
        string multiMonStatus = monitors.Count <= 1
            ? "Single-display topology (multi-monitor rendering untested)"
            : (activePlaybackWindowCount > 1
                ? $"Multi-monitor rendering active ({activePlaybackWindowCount} windows)"
                : "Multi-display detected (multi-monitor rendering not currently active)");
        string topology = $"{monitors.Count} display(s): " +
            string.Join("; ", monitors.Select(m => $"{m.Width}x{m.Height}@{m.X},{m.Y}{(m.IsPrimary ? " [Primary]" : "")}")) +
            $" | {multiMonStatus}";

        progress?.Report("Evaluating Adaptive Engine & resource usage...");
        var adaptive = adaptiveEngine.Evaluate(settings, isPaused: !isWallpaperPlaying && false, actualFps, 0, droppedFrames);
        string hwDecodeModeText = !isWallpaperPlaying
            ? $"Inactive (Idle; policy={(adaptive.UseHardwareDecode ? "Hardware DXVA/D3D11" : "Software")})"
            : VlcEngineService.HardwareDecodeState switch
            {
                HardwareDecodeRuntimeState.Active => $"Active ({VlcEngineService.SelectedDecoderName} / {VlcEngineService.SelectedVoutName})",
                HardwareDecodeRuntimeState.SoftwareFallback => $"SoftwareFallback ({VlcEngineService.SelectedDecoderName})",
                HardwareDecodeRuntimeState.Unsupported => "Unsupported (No HW GPU adapter)",
                _ => $"Unknown (Requested={adaptive.UseHardwareDecode}, Decoder={VlcEngineService.SelectedDecoderName})"
            };

        string sessionLabel = dispDiag.IsPhysicalInteractiveSession
            ? $"Physical desktop {dispDiag.WindowStationName}\\{dispDiag.DesktopName} (Session {dispDiag.SessionId}, DWM={dispDiag.IsDwmCompositionEnabled})"
            : $"Simulated/non-physical desktop {dispDiag.WindowStationName}\\{dispDiag.DesktopName} (Session {dispDiag.SessionId}, DWM={dispDiag.IsDwmCompositionEnabled}) — NOT physical WorkerW validation";

        using var proc = Process.GetCurrentProcess();
        double cpuSec = Math.Round(proc.TotalProcessorTime.TotalSeconds, 2);
        double ramMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);
        var recentErrors = AppLogger.GetRecentErrorMessages(8);

        var checks = new List<DiagnosticCheckItem>
        {
            new("Environment", "Windows Edition & Architecture", Environment.Is64BitProcess ? DiagnosticStatus.PASS : DiagnosticStatus.WARNING,
                $"{editionCaps.Summary} | x64={Environment.Is64BitProcess}"),
            new("Display", "Interactive Desktop Session",
                dispDiag.IsPhysicalInteractiveSession ? DiagnosticStatus.PASS : DiagnosticStatus.WARNING,
                sessionLabel),
            new("GPU", "Graphics Adapter & Driver",
                dispDiag.HasRealDisplayAdapter ? DiagnosticStatus.PASS : DiagnosticStatus.WARNING,
                $"{gpuName} (Driver {gpuDriver})"),
            new("Decoder", "Native & LibVLC Decoders",
                hasNativeDecoder ? DiagnosticStatus.PASS : DiagnosticStatus.WARNING,
                decoderCaps),
            new("Adaptive", "MotionLock Adaptive Engine",
                adaptive.QualityReduced ? DiagnosticStatus.WARNING : DiagnosticStatus.PASS,
                $"{adaptive.Profile} | PolicyHW={adaptive.UseHardwareDecode} | Cap={adaptive.TargetFpsCap} FPS | {adaptive.Reason}"),
            new("Monitors", "Active Display Topology",
                monitors.Count > 0 ? DiagnosticStatus.PASS : DiagnosticStatus.FAIL,
                topology),
            new("Errors", "Recent Playback/Recovery Errors",
                recentErrors.Count == 0 ? DiagnosticStatus.PASS : DiagnosticStatus.WARNING,
                recentErrors.Count == 0 ? "No recent errors recorded." : $"{recentErrors.Count} recent error(s) in log (paths redacted).")
        };

        var overall = checks.Any(c => c.Status == DiagnosticStatus.FAIL)
            ? DiagnosticStatus.FAIL
            : checks.Any(c => c.Status == DiagnosticStatus.WARNING)
                ? DiagnosticStatus.WARNING
                : DiagnosticStatus.PASS;

        return new ProductionDiagnosticsReport(
            TimestampUtc: DateTimeOffset.UtcNow,
            ApplicationVersion: "1.0.2",
            OsDescription: RuntimeInformation.OSDescription,
            OsArchitecture: RuntimeInformation.OSArchitecture.ToString(),
            Is64BitProcess: Environment.Is64BitProcess,
            GpuAdapterName: gpuName,
            GpuDriverVersion: gpuDriver,
            DecoderCapabilities: decoderCaps,
            MonitorTopology: topology,
            DesktopSessionSummary: dispDiag.Summary,
            WallpaperRenderingStatus: AppLogger.RedactPersonalPaths(wallpaperStatus),
            HardwareDecodingMode: hwDecodeModeText,
            ActualFps: Math.Round(actualFps, 2),
            DroppedFrames: droppedFrames,
            ProcessCpuSeconds: cpuSec,
            WorkingSetMb: ramMb,
            RecentPlaybackErrors: recentErrors,
            OverallStatus: overall,
            Checks: checks);
    }

    public static string ExportJson(ProductionDiagnosticsReport report, string? outputPath = null)
    {
        Directory.CreateDirectory(DiagnosticsDirectory);
        var path = outputPath ?? Path.Combine(DiagnosticsDirectory, $"diagnostics_{DateTime.Now:yyyyMMdd_HHmmss}.json");
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(report, JsonOptions), Encoding.UTF8);
        return path;
    }

    public static string ExportTxt(ProductionDiagnosticsReport report, string? outputPath = null)
    {
        Directory.CreateDirectory(DiagnosticsDirectory);
        var path = outputPath ?? Path.Combine(DiagnosticsDirectory, $"diagnostics_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine($"MotionLock Studio {report.ApplicationVersion} — Production Diagnostics Report");
        sb.AppendLine($"Generated (UTC): {report.TimestampUtc:O}");
        sb.AppendLine($"Overall Status : {report.OverallStatus}");
        sb.AppendLine($"OS             : {report.OsDescription} ({report.OsArchitecture}, x64={report.Is64BitProcess})");
        sb.AppendLine($"GPU / Driver   : {report.GpuAdapterName} ({report.GpuDriverVersion})");
        sb.AppendLine($"Decoders       : {report.DecoderCapabilities}");
        sb.AppendLine($"Decode Mode    : {report.HardwareDecodingMode}");
        sb.AppendLine($"Monitors       : {report.MonitorTopology}");
        sb.AppendLine($"Session        : {report.DesktopSessionSummary}");
        sb.AppendLine($"Wallpaper      : {report.WallpaperRenderingStatus}");
        sb.AppendLine($"Performance    : ActualFps={report.ActualFps:F2}, Dropped={report.DroppedFrames}, CPU={report.ProcessCpuSeconds:F2}s, RAM={report.WorkingSetMb:F1} MB");
        sb.AppendLine();
        sb.AppendLine("--- Checks ---");
        foreach (var c in report.Checks)
            sb.AppendLine($"[{c.Status}] [{c.Category}] {c.Name}: {c.Detail}");

        if (report.RecentPlaybackErrors.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- Recent Errors (Paths Redacted) ---");
            foreach (var err in report.RecentPlaybackErrors)
                sb.AppendLine($"- {err}");
        }

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        return path;
    }

    public static string ExportSupportBundle(
        ProductionDiagnosticsReport report,
        AppSettings settings,
        string? outputZipPath = null)
    {
        Directory.CreateDirectory(DiagnosticsDirectory);
        var zipPath = outputZipPath ?? Path.Combine(
            DiagnosticsDirectory,
            $"MotionLockStudio_SupportBundle_{DateTime.Now:yyyyMMdd_HHmmss}.zip");

        var zipDir = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(zipDir))
            Directory.CreateDirectory(zipDir);

        var stageDir = Path.Combine(Path.GetTempPath(), $"MotionLockSupport_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stageDir);

        try
        {
            ExportJson(report, Path.Combine(stageDir, "diagnostics.json"));
            ExportTxt(report, Path.Combine(stageDir, "diagnostics.txt"));

            var rawLogs = AppLogger.ReadRecentLines(300);
            var sanitizedLogs = AppLogger.RedactPersonalPaths(rawLogs);
            File.WriteAllText(Path.Combine(stageDir, "app_logs_sanitized.log"), sanitizedLogs, Encoding.UTF8);

            var safeConfig = new
            {
                settings.ThemeMode,
                settings.Language,
                settings.VideoStretchMode,
                settings.HardwareAcceleration,
                settings.AdaptiveProfile,
                settings.DesktopMonitorMode,
                settings.RotationEnabled,
                settings.RotationOrder,
                settings.RotationIntervalMinutes,
                settings.ScreensaverMuted,
                settings.SyncLockScreenOnSessionLock,
                settings.AllowDesktopFallback,
                settings.StartWithWindows,
                settings.HasCompletedOnboarding
            };
            File.WriteAllText(
                Path.Combine(stageDir, "config_metadata.json"),
                JsonSerializer.Serialize(safeConfig, JsonOptions),
                Encoding.UTF8);

            var versionInfo = new StringBuilder()
                .AppendLine($"Application: MotionLock Studio {report.ApplicationVersion}")
                .AppendLine($"OS: {report.OsDescription} ({report.OsArchitecture}, x64={report.Is64BitProcess})")
                .AppendLine($"GeneratedUtc: {report.TimestampUtc:O}")
                .ToString();
            File.WriteAllText(Path.Combine(stageDir, "version_info.txt"), versionInfo, Encoding.UTF8);

            if (File.Exists(zipPath))
                File.Delete(zipPath);

            ZipFile.CreateFromDirectory(stageDir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
            return zipPath;
        }
        finally
        {
            try
            {
                if (Directory.Exists(stageDir))
                    Directory.Delete(stageDir, recursive: true);
            }
            catch { }
        }
    }

    private static (string Name, string Driver) QueryGpuDriverInfo(string fallbackName)
    {
        try
        {
            using var classKey = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (classKey != null)
            {
                string? firstDesc = null;
                string? firstVer = null;
                foreach (var subName in classKey.GetSubKeyNames())
                {
                    if (!int.TryParse(subName, out _)) continue;
                    using var subKey = classKey.OpenSubKey(subName);
                    if (subKey == null) continue;
                    var desc = subKey.GetValue("DriverDesc")?.ToString();
                    var ver = subKey.GetValue("DriverVersion")?.ToString();
                    if (string.IsNullOrWhiteSpace(desc)) continue;

                    firstDesc ??= desc;
                    firstVer ??= string.IsNullOrWhiteSpace(ver) ? "Unknown" : ver;

                    if (!string.IsNullOrWhiteSpace(fallbackName) &&
                        desc.Contains(fallbackName, StringComparison.OrdinalIgnoreCase))
                    {
                        return (desc, string.IsNullOrWhiteSpace(ver) ? "Unknown" : ver);
                    }
                }

                if (!string.IsNullOrWhiteSpace(firstDesc))
                    return (firstDesc, firstVer ?? "Unknown");
            }
        }
        catch { }
        return (fallbackName, "Unknown");
    }
}
