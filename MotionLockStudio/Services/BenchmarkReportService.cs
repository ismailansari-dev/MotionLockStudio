using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using MotionLockStudio.Services.Experimental;

namespace MotionLockStudio.Services;

public sealed record BenchmarkRunReport(
    DateTimeOffset TimestampUtc,
    string Profile,
    bool SoftwareRendering,
    bool IsPhysicalInteractiveSession,
    string VerificationStatus,
    string DesktopSession,
    string DisplayAdapter,
    int WarmupSeconds,
    int MeasureSeconds,
    long DecodedFrames,
    double DecoderThroughputFps,
    long PresentedFrames,
    double PresentedFps,
    long DroppedFrames,
    double AvgFrameIntervalMs,
    double P95FrameIntervalMs,
    double MaxFrameIntervalMs,
    double AvgDecodeMs,
    double ProcessCpuSeconds,
    double WorkingSetMb);

public static class BenchmarkReportService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string BenchmarksFolder { get; } = Path.Combine(
        SettingsStore.SettingsFolder, "benchmarks");

    public static string ExportJson(BenchmarkRunReport report, string? path = null)
    {
        Directory.CreateDirectory(BenchmarksFolder);
        var outPath = path ?? Path.Combine(BenchmarksFolder, $"benchmark_{DateTime.Now:yyyyMMdd_HHmmss}.json");
        File.WriteAllText(outPath, JsonSerializer.Serialize(report, JsonOptions), Encoding.UTF8);
        return outPath;
    }

    public static string ExportCsv(BenchmarkRunReport report, string? path = null)
    {
        Directory.CreateDirectory(BenchmarksFolder);
        var outPath = path ?? Path.Combine(BenchmarksFolder, $"benchmark_{DateTime.Now:yyyyMMdd_HHmmss}.csv");

        var sb = new StringBuilder();
        sb.AppendLine("TimestampUtc,Profile,SoftwareRendering,IsPhysicalInteractiveSession,VerificationStatus,DesktopSession,DisplayAdapter,WarmupSec,MeasureSec,DecodedFrames,DecoderFps,PresentedFrames,PresentedFps,DroppedFrames,AvgIntervalMs,P95IntervalMs,MaxIntervalMs,AvgDecodeMs,CpuSec,WorkingSetMb");
        sb.AppendLine(string.Join(",",
            Quote(report.TimestampUtc.ToString("O")),
            Quote(report.Profile),
            report.SoftwareRendering,
            report.IsPhysicalInteractiveSession,
            Quote(report.VerificationStatus),
            Quote(report.DesktopSession),
            Quote(report.DisplayAdapter),
            report.WarmupSeconds,
            report.MeasureSeconds,
            report.DecodedFrames,
            report.DecoderThroughputFps.ToString("0.00", CultureInfo.InvariantCulture),
            report.PresentedFrames,
            report.PresentedFps.ToString("0.00", CultureInfo.InvariantCulture),
            report.DroppedFrames,
            report.AvgFrameIntervalMs.ToString("0.00", CultureInfo.InvariantCulture),
            report.P95FrameIntervalMs.ToString("0.00", CultureInfo.InvariantCulture),
            report.MaxFrameIntervalMs.ToString("0.00", CultureInfo.InvariantCulture),
            report.AvgDecodeMs.ToString("0.00", CultureInfo.InvariantCulture),
            report.ProcessCpuSeconds.ToString("0.00", CultureInfo.InvariantCulture),
            report.WorkingSetMb.ToString("0.0", CultureInfo.InvariantCulture)));

        File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
        return outPath;
    }

    private static string Quote(string s) => $"\"{s.Replace("\"", "\"\"")}\"";
}
