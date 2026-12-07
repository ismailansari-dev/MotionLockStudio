using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MotionLockStudio.Models;
using MotionLockStudio.Services;
using MotionLockStudio.Services.Experimental;

namespace MotionLockStudio.Views;

/// <summary>
/// Standalone desktop XAML test harness verifying MotionLockDecoder.dll -> LockScreenFrameRingBuffer
/// -> WriteableBitmap rendering, pacing, scaling, and original-background restoration without LogonUI.exe.
/// </summary>
public partial class RendererHarnessWindow : Window
{
    private readonly AppSettings _settings;
    private readonly string? _videoPathOverride;
    private readonly WpfWriteableBitmapXamlTarget _xamlTarget;
    private ExperimentalLockScreenSessionController? _controller;
    private DispatcherTimer? _telemetryTimer;

    public RendererHarnessWindow(string? videoPathOverride = null)
    {
        InitializeComponent();
        _settings = SettingsStore.Load();
        _videoPathOverride = videoPathOverride;
        _xamlTarget = new WpfWriteableBitmapXamlTarget(RenderSurface);

        // Seed an original static background so Stop & Restore proves original-source restoration.
        SeedFallbackOriginalBackground();
        ClockText.Text = DateTime.Now.ToString("HH:mm");
    }

    private void SeedFallbackOriginalBackground()
    {
        if (File.Exists(LockScreenFrameService.DefaultExportPath))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(LockScreenFrameService.DefaultExportPath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            RenderSurface.Source = bmp;
        }
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        await StartHarnessAsync();
    }

    public async Task<bool> StartHarnessAsync()
    {
        var sourcePath = _videoPathOverride
            ?? _settings.ExperimentalLockVideoPath
            ?? _settings.DesktopWallpaperPath
            ?? _settings.VideoPath;

        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            TelemetryText.Text = "No valid video selected.";
            return false;
        }

        StartBtn.IsEnabled = false;
        var profile = (ProfileCombo.SelectedItem as ComboBoxItem)?.Tag as string == "1080p"
            ? LockScreenRenderProfile.Profile1080p
            : LockScreenRenderProfile.Profile720p;

        // Separate H.264 transcoding from playback: complete caching before starting the render loop.
        string playablePath = sourcePath;
        if (!sourcePath.EndsWith("_h264_cache.mp4", StringComparison.OrdinalIgnoreCase))
        {
            var cacheDir = Path.Combine(SettingsStore.SettingsFolder, "cache");
            var cacheFile = Path.Combine(cacheDir, $"{Path.GetFileNameWithoutExtension(sourcePath)}_{profile}_h264_cache.mp4");
            if (!File.Exists(cacheFile))
            {
                TelemetryText.Text = "Preparing H.264 Media Foundation cache...";
                bool ok = await ExperimentalLockScreenGateService.PrepareCompatibleH264CacheAsync(sourcePath, cacheFile, profile);
                if (!ok)
                {
                    TelemetryText.Text = "H.264 cache preparation failed.";
                    StartBtn.IsEnabled = true;
                    return false;
                }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            playablePath = cacheFile;
        }

        _settings.ExperimentalLockVideoPath = playablePath;
        var frameSource = new NativeMediaFoundationFrameSource();
        _controller?.Dispose();
        _controller = new ExperimentalLockScreenSessionController(_settings, frameSource, _xamlTarget);

        ApplySelectedScale();
        var cfg = new LockScreenRendererConfig(playablePath, profile, HardwareDecode: true, Muted: true, Loop: true, DimPercent: 15);
        if (!_controller.StartPacedBackgroundLoop(Dispatcher, cfg, maxFps: 30))
        {
            TelemetryText.Text = _controller.LastStatus;
            StartBtn.IsEnabled = true;
            return false;
        }

        StopBtn.IsEnabled = true;

        _telemetryTimer?.Stop();
        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _telemetryTimer.Tick += (_, _) => UpdateTelemetry();
        _telemetryTimer.Start();
        UpdateTelemetry();
        return true;
    }

    private void UpdateTelemetry()
    {
        if (_controller is null) return;
        var m = _controller.GetMetricsSnapshot();
        long ramMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        TelemetryText.Text =
            $"FPS: {m.PresentedFps:0.0} | Decoded: {m.DecodedFrames} ({m.DecoderThroughputFps:0.0}/s, {m.AvgDecodeMs:0.0}ms) | " +
            $"Frames: {m.PresentedFrames} | Dropped: {m.DroppedFrames} | " +
            $"Interval(avg/p95/max): {m.AvgFrameIntervalMs:0.0}/{m.P95FrameIntervalMs:0.0}/{m.MaxFrameIntervalMs:0.0}ms | RAM: {ramMb} MB";
    }

    private void ScaleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplySelectedScale();
    }

    private void ApplySelectedScale()
    {
        var tag = (ScaleCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        _xamlTarget.ApplyScalingMode(VideoScalingService.ParseMode(tag));
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        StopHarness();
    }

    public void StopHarness()
    {
        _telemetryTimer?.Stop();
        _telemetryTimer = null;
        _controller?.Dispose();
        _controller = null;
        StartBtn.IsEnabled = true;
        StopBtn.IsEnabled = false;
        TelemetryText.Text = "Stopped; original background restored.";
    }

    protected override void OnClosed(EventArgs e)
    {
        StopHarness();
        base.OnClosed(e);
    }
}
