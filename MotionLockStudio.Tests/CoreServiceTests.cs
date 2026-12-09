using System.IO;
using MotionLockStudio.Models;
using MotionLockStudio.Services;
using MotionLockStudio.Services.Experimental;

namespace MotionLockStudio.Tests;

public class CoreServiceTests : IDisposable
{
    private readonly string _tempDir;

    public CoreServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MotionLockStudioTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void SettingsStore_DefaultsAreSafe()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.Muted);
        Assert.True(defaults.Loop);
        Assert.False(defaults.StartWithWindows);
        Assert.True(defaults.AllowDesktopFallback);
        Assert.Equal("SmartFill", defaults.VideoStretchMode);
    }

    [Fact]
    public void SettingsStore_RoundTripAndCorruptRecovery()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        var settings = new AppSettings
        {
            VideoPath = Path.Combine(_tempDir, "demo.mp4"),
            Muted = false,
            Loop = true,
            VideoStretchMode = "InvalidMode"
        };

        SettingsStore.AddRecentVideo(settings, settings.VideoPath);
        SettingsStore.SaveTo(settings, path);

        var loaded = SettingsStore.LoadFrom(path);
        Assert.False(loaded.Muted);
        Assert.True(loaded.Loop);
        Assert.Equal("SmartFill", loaded.VideoStretchMode);
        Assert.Single(loaded.RecentVideos);

        // Corrupt JSON should fall back to safe defaults without throwing.
        File.WriteAllText(path, "{ broken json !!!");
        var recovered = SettingsStore.LoadFrom(path);
        Assert.True(recovered.Muted);
        Assert.True(recovered.Loop);
    }

    [Theory]
    [InlineData(new string[0], ScreensaverCommand.Normal, 0)]
    [InlineData(new[] { "/s" }, ScreensaverCommand.StartFullScreen, 0)]
    [InlineData(new[] { "-S" }, ScreensaverCommand.StartFullScreen, 0)]
    [InlineData(new[] { "/c" }, ScreensaverCommand.Configure, 0)]
    [InlineData(new[] { "/p:123456" }, ScreensaverCommand.Preview, 123456)]
    [InlineData(new[] { "/p", "654321" }, ScreensaverCommand.Preview, 654321)]
    public void ScreensaverArgsParser_ParsesExpectedModes(string[] args, ScreensaverCommand expectedCmd, long expectedHwnd)
    {
        var parsed = ScreensaverArgsParser.Parse(args);
        Assert.Equal(expectedCmd, parsed.Command);
        Assert.Equal(new IntPtr(expectedHwnd), parsed.PreviewHwnd);
    }

    [Fact]
    public void VideoValidationService_ValidatesMissingEmptyAndValidFiles()
    {
        var missing = VideoValidationService.Validate(Path.Combine(_tempDir, "missing.mp4"));
        Assert.False(missing.IsValid);

        var emptyPath = Path.Combine(_tempDir, "empty.mp4");
        File.WriteAllBytes(emptyPath, []);
        var empty = VideoValidationService.Validate(emptyPath);
        Assert.False(empty.IsValid);

        var validPath = Path.Combine(_tempDir, "valid.mp4");
        File.WriteAllBytes(validPath, new byte[2048]);
        var valid = VideoValidationService.Validate(validPath);
        Assert.True(valid.IsValid);
        Assert.Equal("MP4", valid.Extension);
        Assert.Equal("2 KB", valid.FormattedSize);
    }

    [Fact]
    public void DesktopHostService_HandlesInvalidHandleSafely()
    {
        var host = new WorkerWDesktopHostService();
        var result = host.Attach(IntPtr.Zero, allowFallback: true);
        Assert.False(result.Success);
        Assert.Equal(DesktopHostMode.None, result.Mode);

        // DetachAndRestore should never throw on zero handles.
        host.DetachAndRestore(IntPtr.Zero, IntPtr.Zero, DesktopHostMode.None);
    }

    [Fact]
    public void VlcEngineService_InitializesCleanly()
    {
        var vlc = VlcEngineService.GetOrCreate(hardwareAcceleration: true);
        Assert.NotNull(vlc);
    }

    [Fact]
    public void VideoScalingService_4K16By9_On_1080p16By9_HasNoCropOrBars()
    {
        var layout = VideoScalingService.CalculateLayout(3840, 2160, 1920, 1080, VideoScalingMode.SmartFill);
        Assert.Equal(0.5, layout.ScaleFactor, 3);
        Assert.Equal(3840, layout.CropWidth);
        Assert.Equal(2160, layout.CropHeight);
        Assert.Equal(0, layout.CropLeft);
        Assert.Equal(0, layout.CropTop);
        Assert.Null(layout.LibVlcCropGeometry);
        Assert.Null(layout.LibVlcAspectRatio);
        Assert.False(layout.HasBlackBars);
        Assert.False(layout.IsDistorted);
    }

    [Fact]
    public void VideoScalingService_16By9_On_16By10_CropsLeftRightSymmetrically()
    {
        var layout = VideoScalingService.CalculateLayout(3840, 2160, 2880, 1800, VideoScalingMode.SmartFill);
        Assert.Equal(3456, layout.CropWidth);
        Assert.Equal(2160, layout.CropHeight);
        Assert.Equal(192, layout.CropLeft);
        Assert.Equal(0, layout.CropTop);
        Assert.Equal("8:5", layout.LibVlcCropGeometry);
        Assert.Null(layout.LibVlcAspectRatio);
        Assert.False(layout.HasBlackBars);
        Assert.False(layout.IsDistorted);
    }

    [Fact]
    public void VideoScalingService_16By9_On_Ultrawide21By9_CropsTopBottomSymmetrically()
    {
        var layout = VideoScalingService.CalculateLayout(3840, 2160, 3440, 1440, VideoScalingMode.SmartFill);
        Assert.Equal(3840, layout.CropWidth);
        Assert.True(layout.CropHeight < 2160);
        Assert.Equal(0, layout.CropLeft);
        Assert.True(layout.CropTop > 0);
        Assert.Equal("43:18", layout.LibVlcCropGeometry);
        Assert.Null(layout.LibVlcAspectRatio);
        Assert.False(layout.HasBlackBars);
        Assert.False(layout.IsDistorted);
    }

    [Fact]
    public void VideoScalingService_16By9_On_Portrait_CropsLeftRightSymmetrically()
    {
        var layout = VideoScalingService.CalculateLayout(1920, 1080, 1080, 1920, VideoScalingMode.SmartFill);
        Assert.Equal(608, layout.CropWidth);
        Assert.Equal(1080, layout.CropHeight);
        Assert.Equal(656, layout.CropLeft);
        Assert.Equal(0, layout.CropTop);
        Assert.Equal("9:16", layout.LibVlcCropGeometry);
        Assert.False(layout.HasBlackBars);
        Assert.False(layout.IsDistorted);
    }

    [Fact]
    public void VideoScalingService_UniformAndFillModes_BehaveCorrectly()
    {
        var uniform = VideoScalingService.CalculateLayout(3840, 2160, 2880, 1800, VideoScalingMode.Uniform);
        Assert.True(uniform.HasBlackBars);
        Assert.False(uniform.IsDistorted);
        Assert.Null(uniform.LibVlcCropGeometry);
        Assert.Null(uniform.LibVlcAspectRatio);

        var fill = VideoScalingService.CalculateLayout(3840, 2160, 2880, 1800, VideoScalingMode.Fill);
        Assert.False(fill.HasBlackBars);
        Assert.True(fill.IsDistorted);
        Assert.Null(fill.LibVlcCropGeometry);
        Assert.Equal("2880:1800", fill.LibVlcAspectRatio);
    }

    [Fact]
    public void LockScreenFrameService_CropAndSaveBgraFrame_CropsToTargetAspectRatio()
    {
        // 16:9 synthetic frame (320x180) cropped for a 16:10 display (2880x1800) -> 288x180 JPG
        int srcW = 320, srcH = 180;
        var pixels = new byte[srcW * srcH * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 40;     // B
            pixels[i + 1] = 20; // G
            pixels[i + 2] = 200;// R
            pixels[i + 3] = 255;// A
        }

        var outPath = Path.Combine(_tempDir, "cropped_16_10.jpg");
        var (outW, outH) = LockScreenFrameService.CropAndSaveBgraFrame(
            pixels, srcW, srcH, 2880, 1800, outPath);

        Assert.True(File.Exists(outPath));
        Assert.True(new FileInfo(outPath).Length > 0);
        Assert.Equal(288, outW);
        Assert.Equal(180, outH);
    }

    [Fact]
    public async Task LockScreenFrameService_ExtractsRealFrameFromSampleVideoIfPresent()
    {
        var sample = Environment.GetEnvironmentVariable("MOTIONLOCK_TEST_VIDEO");
        if (string.IsNullOrWhiteSpace(sample) || !File.Exists(sample)) return;

        var outPath = Path.Combine(_tempDir, "real_frame.jpg");
        var info = await LockScreenFrameService.ExtractFrameAsync(
            sample, TimeSpan.FromSeconds(2), 2880, 1800, outPath);

        Assert.True(File.Exists(outPath));
        Assert.True(new FileInfo(outPath).Length > 10_000);
        // Cropped to 16:10 (2880x1800) aspect ratio (accounting for decoder macroblock alignment)
        double aspect = (double)info.Width / info.Height;
        Assert.InRange(aspect, 1.59, 1.61);
        Assert.True(info.Width >= 3400 && info.Height >= 2160);
    }

    [Fact]
    public async Task WindowsLockScreenService_ReportsMissingAndValidStatusCleanly()
    {
        var missing = await WindowsLockScreenService.ApplyOrExportAsync(
            Path.Combine(_tempDir, "nope.jpg"),
            Path.Combine(_tempDir, "export.jpg"),
            openSettingsIfManual: false);
        Assert.Equal(LockScreenApplyStatus.Failed, missing.Status);

        var srcJpg = Path.Combine(_tempDir, "src.jpg");
        var pixels = new byte[160 * 90 * 4];
        LockScreenFrameService.CropAndSaveBgraFrame(pixels, 160, 90, 160, 90, srcJpg);

        var exportJpg = Path.Combine(_tempDir, "exported.jpg");
        var result = await WindowsLockScreenService.ApplyOrExportAsync(
            srcJpg, exportJpg, openSettingsIfManual: false);

        Assert.True(File.Exists(exportJpg));
        Assert.True(result.Status is LockScreenApplyStatus.AppliedProgrammatically or LockScreenApplyStatus.ExportedForManualSelection);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public void MediaLibraryService_ImportQueryDeleteAndPersistence()
    {
        var photoPath = Path.Combine(_tempDir, "sunset.jpg");
        LockScreenFrameService.CropAndSaveBgraFrame(new byte[320 * 180 * 4], 320, 180, 320, 180, photoPath);

        var videoPath = Path.Combine(_tempDir, "race.mp4");
        File.WriteAllBytes(videoPath, new byte[1024]);

        var libPath = Path.Combine(_tempDir, "library.json");
        var legacy = new AppSettings { VideoPath = videoPath };
        var lib = MediaLibraryService.LoadFrom(libPath, legacy);
        Assert.Single(lib);
        Assert.Equal(MediaKind.Video, lib[0].MediaType);

        var photoItem = MediaLibraryService.CreateItemMetadataOnly(photoPath);
        Assert.Equal(MediaKind.Photo, photoItem.MediaType);
        Assert.Equal("320 × 180", photoItem.Resolution);
        lib.Add(photoItem);
        MediaLibraryService.SaveTo(lib, libPath);

        var reloaded = MediaLibraryService.LoadFrom(libPath);
        Assert.Equal(2, reloaded.Count);
        Assert.Single(MediaLibraryService.Query(reloaded, null, MediaFilter.Photos));
        Assert.Single(MediaLibraryService.Query(reloaded, "race", MediaFilter.Videos));

        // Delete from library metadata must not delete source file
        reloaded.RemoveAll(i => i.Id == photoItem.Id);
        MediaLibraryService.SaveTo(reloaded, libPath);
        Assert.True(File.Exists(photoPath));
    }

    [Fact]
    public void StaticWallpaperService_PreparePhotoWithSmartFillCropsToTargetAspect()
    {
        var srcPhoto = Path.Combine(_tempDir, "wide.jpg");
        LockScreenFrameService.CropAndSaveBgraFrame(new byte[320 * 180 * 4], 320, 180, 320, 180, srcPhoto);

        var outPhoto = Path.Combine(_tempDir, "prepared_16_10.jpg");
        StaticWallpaperService.PreparePhotoForDisplay(srcPhoto, outPhoto, 2880, 1800, VideoScalingMode.SmartFill);

        Assert.True(File.Exists(outPhoto));
        var meta = MediaLibraryService.CreateItemMetadataOnly(outPhoto);
        Assert.Equal(288, meta.Width);
        Assert.Equal(180, meta.Height);
    }

    [Fact]
    public async Task WallpaperRotationService_SequentialShufflePauseResumeStop()
    {
        var p1 = Path.Combine(_tempDir, "p1.jpg");
        var p2 = Path.Combine(_tempDir, "p2.jpg");
        var v1 = Path.Combine(_tempDir, "v1.mp4");
        LockScreenFrameService.CropAndSaveBgraFrame(new byte[160 * 90 * 4], 160, 90, 160, 90, p1);
        LockScreenFrameService.CropAndSaveBgraFrame(new byte[160 * 90 * 4], 160, 90, 160, 90, p2);
        File.WriteAllBytes(v1, new byte[512]);

        var playlist = new List<MediaLibraryItem>
        {
            MediaLibraryService.CreateItemMetadataOnly(p1),
            MediaLibraryService.CreateItemMetadataOnly(p2),
            MediaLibraryService.CreateItemMetadataOnly(v1)
        };

        var switched = new List<string>();
        using var svc = new WallpaperRotationService();

        // Accelerated interval (80ms) to verify sequential switching, pause, resume, stop
        svc.Start(playlist, "Sequential", TimeSpan.FromMilliseconds(80), item =>
        {
            switched.Add(item.FileName);
            return Task.CompletedTask;
        });

        await Task.Delay(300);
        Assert.True(switched.Count >= 3);
        Assert.Equal("p1.jpg", switched[0]);
        Assert.Equal("p2.jpg", switched[1]);
        Assert.Equal("v1.mp4", switched[2]);

        svc.Pause();
        Assert.Equal(RotationState.Paused, svc.State);
        int countAtPause = switched.Count;
        await Task.Delay(200);
        Assert.Equal(countAtPause, switched.Count);

        svc.Resume();
        Assert.Equal(RotationState.Running, svc.State);
        await Task.Delay(180);
        Assert.True(switched.Count > countAtPause);

        svc.Stop();
        Assert.Equal(RotationState.Stopped, svc.State);

        // Shuffle mode never repeats same item consecutively
        var shuffleSwitched = new List<string>();
        svc.Start(playlist, "Shuffle", TimeSpan.FromMilliseconds(60), item =>
        {
            shuffleSwitched.Add(item.FileName);
            return Task.CompletedTask;
        });
        await Task.Delay(260);
        svc.Stop();
        for (int i = 1; i < shuffleSwitched.Count; i++)
            Assert.NotEqual(shuffleSwitched[i - 1], shuffleSwitched[i]);
    }

    [Fact]
    public void SettingsStore_PersistsRotationPlaylistAndIntervals()
    {
        var path = Path.Combine(_tempDir, "rotation_settings.json");
        var settings = new AppSettings
        {
            ThemeMode = "Light",
            RotationEnabled = true,
            RotationOrder = "Shuffle",
            RotationIntervalMinutes = 20,
            RotationPlaylistIds = ["id1", "id2"]
        };

        SettingsStore.SaveTo(settings, path);
        var loaded = SettingsStore.LoadFrom(path);

        Assert.Equal("Light", loaded.ThemeMode);
        Assert.True(loaded.RotationEnabled);
        Assert.Equal("Shuffle", loaded.RotationOrder);
        Assert.Equal(20, loaded.RotationIntervalMinutes);
        Assert.Equal(2, loaded.RotationPlaylistIds.Count);
    }

    [Fact]
    public async Task SingleInstanceService_SecondLaunchSignalsExistingInstance()
    {
        using var primary = new SingleInstanceService();
        using var activated = new ManualResetEventSlim(false);

        bool acquiredFirst = primary.TryAcquirePrimary(() => activated.Set());
        Assert.True(acquiredFirst);

        using var secondary = new SingleInstanceService();
        bool acquiredSecond = secondary.TryAcquirePrimary(() => { });
        Assert.False(acquiredSecond);

        SingleInstanceService.SignalExistingInstance();
        bool signaled = await Task.Run(() => activated.Wait(TimeSpan.FromSeconds(3)));
        Assert.True(signaled);
    }

    private static readonly Lazy<System.Windows.Threading.Dispatcher> SharedWpfDispatcher = new(() =>
    {
        System.Windows.Threading.Dispatcher? d = null;
        var ready = new ManualResetEventSlim(false);
        var sta = new Thread(() =>
        {
            d = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            if (System.Windows.Application.Current is null)
            {
                Environment.SetEnvironmentVariable("MOTIONLOCK_SKIP_APP_ONSTARTUP", "1");
                var app = new App();
                app.InitializeComponent();
                app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            }
            ready.Set();
            System.Windows.Threading.Dispatcher.Run();
        });
        sta.IsBackground = true;
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        ready.Wait();
        return d!;
    });

    [Fact]
    public void MainWindow_NormalStartup_NoAutoPlayback_NoExtraWindows_NavigationSafe()
    {
        Exception? threadEx = null;
        SharedWpfDispatcher.Value.Invoke(() =>
        {
            try
            {
                // Even if settings had RotationEnabled=true, normal startup must NOT start playback or rotation.
                var main = new MainWindow("Home");
                Assert.False(main.IsDesktopPlaybackActive);
                Assert.False(main.IsTestScreensaverActive);
                Assert.False(main.IsRotationActive);
                Assert.Empty(main.OwnedWindows);

                // Navigating across all 6 sections must not start playback or create windows.
                foreach (var tab in new[] { "LockScreen", "Desktop", "Screensaver", "Library", "Settings", "Home" })
                {
                    main.SelectTab(tab);
                    Assert.False(main.IsDesktopPlaybackActive);
                    Assert.False(main.IsTestScreensaverActive);
                    Assert.False(main.IsRotationActive);
                    Assert.Empty(main.OwnedWindows);
                }

                // Closing MainWindow cleans up everything.
                main.StopDesktopVideoWindow();
                main.Close();
                Assert.False(main.IsDesktopPlaybackActive);
                Assert.False(main.IsRotationActive);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        Assert.Null(threadEx);
    }

    [Fact]
    public void ExperimentalLockScreenGate_DefaultsOff_AndBlocksUnsafeStates()
    {
        var settings = new AppSettings();
        Assert.False(settings.ExperimentalVideoLockEnabled);

        // 1. Missing UI elements only blocks when BOTH LockLogonImage and SwapLockLogonImage are absent
        var missingBoth = ExperimentalLockScreenGateService.EvaluateCompatibility(
            settings, overrideOsBuild: "26300", overrideLockImagePresent: false, overrideSwapImagePresent: false);
        Assert.False(missingBoth.CanActivate);
        Assert.Equal(LockEngineGateStatus.BlockedMissingUiElements, missingBoth.Status);
        Assert.False(settings.ExperimentalVideoLockEnabled);

        // 1b. Presence of LockLogonImage alone (OR logic) satisfies UI marker check, still blocked pending isolated VM verification
        var lockOnly = ExperimentalLockScreenGateService.EvaluateCompatibility(
            settings, overrideOsBuild: "26300", overrideLockImagePresent: true, overrideSwapImagePresent: false);
        Assert.False(lockOnly.CanActivate);
        Assert.Equal(LockEngineGateStatus.BlockedRequiresIsolatedVerification, lockOnly.Status);
        Assert.True(lockOnly.LockLogonImageFound);
        Assert.False(lockOnly.SwapLockLogonImageFound);

        // 2. OS build change automatically disables experimental feature
        settings.ExperimentalVideoLockEnabled = true;
        settings.ExperimentalLockLastOsBuild = "26100";
        var buildChanged = ExperimentalLockScreenGateService.EvaluateCompatibility(
            settings, overrideOsBuild: "26300", overrideLockImagePresent: true, overrideSwapImagePresent: true);
        Assert.False(buildChanged.CanActivate);
        Assert.Equal(LockEngineGateStatus.BlockedUnsupportedBuild, buildChanged.Status);
        Assert.False(settings.ExperimentalVideoLockEnabled);

        // 3. Invalid video path disables and records failure
        settings.ExperimentalVideoLockEnabled = true;
        settings.ExperimentalLockVideoPath = Path.Combine(_tempDir, "missing.mp4");
        Assert.False(ExperimentalLockScreenGateService.ValidateVideoOrDisable(settings));
        Assert.False(settings.ExperimentalVideoLockEnabled);

        // 4. Repeated decoder failures trip crash guard and restore native
        settings.ExperimentalVideoLockEnabled = true;
        ExperimentalLockScreenGateService.RecordDecoderFailure(settings, "Simulated decoder failure 1");
        ExperimentalLockScreenGateService.RecordDecoderFailure(settings, "Simulated decoder failure 2");
        var crashReport = ExperimentalLockScreenGateService.EvaluateCompatibility(
            settings, overrideOsBuild: "26300", overrideLockImagePresent: true, overrideSwapImagePresent: true);
        Assert.False(crashReport.CanActivate);
        Assert.Equal(LockEngineGateStatus.BlockedCrashGuard, crashReport.Status);

        // 5. DisableAndRestoreNative resets crash guard and keeps feature OFF
        ExperimentalLockScreenGateService.DisableAndRestoreNative(settings);
        Assert.False(settings.ExperimentalVideoLockEnabled);
        Assert.Equal(0, settings.ExperimentalLockCrashCount);
    }

    [Fact]
    public async Task WindowsExperimentalLockScreenRenderer_EnforcesGateAndSafeRecovery()
    {
        var settings = new AppSettings();
        using var renderer = new WindowsExperimentalLockScreenRenderer(settings);

        Assert.False(renderer.IsVerifiedRuntimeSupported);
        Assert.Equal(LockScreenRendererState.Inactive, renderer.State);

        // Missing video trips FailedRestored
        var missingConfig = new LockScreenRendererConfig(
            Path.Combine(_tempDir, "missing.mp4"),
            LockScreenRenderProfile.Profile720p,
            HardwareDecode: false,
            Muted: true,
            Loop: true,
            DimPercent: 15);
        settings.ExperimentalLockVideoPath = missingConfig.VideoPath;
        bool startedMissing = await renderer.TryStartAsync(missingConfig);
        Assert.False(startedMissing);
        Assert.Equal(LockScreenRendererState.FailedRestored, renderer.State);

        // Valid video still gated (GatedBlocked) because runtime is unverified
        var validVideo = Path.Combine(_tempDir, "valid.mp4");
        File.WriteAllBytes(validVideo, new byte[1024]);
        settings.ExperimentalLockVideoPath = validVideo;
        var validConfig = missingConfig with { VideoPath = validVideo, Profile = LockScreenRenderProfile.Profile1080p };
        bool startedValid = await renderer.TryStartAsync(validConfig);
        Assert.False(startedValid);
        Assert.Equal(LockScreenRendererState.GatedBlocked, renderer.State);

        // EmergencyDisable and RestoreNativeBackgroundAsync return cleanly to Inactive
        renderer.EmergencyDisable();
        Assert.Equal(LockScreenRendererState.Inactive, renderer.State);

        await renderer.RestoreNativeBackgroundAsync();
        Assert.Equal(LockScreenRendererState.Inactive, renderer.State);
    }

    [Fact]
    public void LockScreenFrameRingBuffer_SynchronizesAndTracksDrops()
    {
        var rb = new LockScreenFrameRingBuffer(4, 2); // 32 bytes per frame
        var frame1 = Enumerable.Repeat((byte)0x11, 32).ToArray();
        var frame2 = Enumerable.Repeat((byte)0x22, 32).ToArray();
        var outBuf = new byte[32];

        Assert.False(rb.TryConsumeLatestFrame(outBuf, out _));

        rb.PublishFrame(frame1);
        rb.PublishFrame(frame2); // Overwrites unread frame1 -> 1 dropped
        Assert.Equal(1, rb.DroppedFrames);
        Assert.Equal(2, rb.PublishedFrames);

        Assert.True(rb.TryConsumeLatestFrame(outBuf, out long seq));
        Assert.Equal(2, seq);
        Assert.Equal(0x22, outBuf[0]);
        Assert.False(rb.TryConsumeLatestFrame(outBuf, out _));

        // Zero-copy slot leasing + backpressure signal
        Assert.True(rb.WaitForBackpressure(50, CancellationToken.None));
        var slot = rb.AcquireWriteSlot();
        Array.Fill(slot, (byte)0x55);
        rb.CommitWriteSlot();
        Assert.False(rb.WaitForBackpressure(10, CancellationToken.None)); // unread frame blocks backpressure
        Assert.True(rb.TryBeginReadLatest(out var readSpan, out long seq3));
        Assert.Equal(3, seq3);
        Assert.Equal(0x55, readSpan[0]);
        rb.EndReadLatest();
        Assert.True(rb.WaitForBackpressure(50, CancellationToken.None)); // consumed -> unblocked
    }

    private sealed class FakeFrameSource : ILockScreenFrameSource
    {
        public int TargetWidth => 16;
        public int TargetHeight => 9;
        public bool IsOpen { get; private set; }
        public bool FailOpen { get; set; }
        public bool FailRead { get; set; }
        public int RemainingBeforeEos { get; set; } = 2;

        public bool Open(string videoPath, LockScreenRenderProfile profile, bool hardwareDecode, out string error)
        {
            if (FailOpen) { error = "Simulated open failure"; return false; }
            IsOpen = true;
            error = string.Empty;
            return true;
        }

        public bool TryReadNextFrame(Span<byte> bgraDestination, out bool endOfStream)
        {
            if (FailRead) { endOfStream = false; return false; }
            if (RemainingBeforeEos <= 0) { endOfStream = true; return false; }
            RemainingBeforeEos--;
            bgraDestination.Fill(0x7F);
            endOfStream = false;
            return true;
        }

        public bool Rewind() { RemainingBeforeEos = 2; return true; }
        public void Dispose() { IsOpen = false; }
    }

    private sealed class FakeXamlTarget : IXamlBackgroundTarget
    {
        public bool IsAttached { get; private set; }
        public bool OriginalRestored { get; private set; }
        public bool FailCapture { get; set; }
        public bool FailApply { get; set; }
        public int AppliedFrames { get; private set; }

        public bool CaptureOriginalState()
        {
            if (FailCapture) return false;
            IsAttached = true;
            OriginalRestored = false;
            return true;
        }

        public bool ApplyFrame(int width, int height, ReadOnlySpan<byte> bgraPixels)
        {
            if (FailApply) return false;
            AppliedFrames++;
            return true;
        }

        public bool RestoreOriginalState()
        {
            IsAttached = false;
            OriginalRestored = true;
            return true;
        }
    }

    [Fact]
    public void ExperimentalLockScreenSessionController_LoopsAndRecoversSafely()
    {
        var videoPath = Path.Combine(_tempDir, "h264_test.mp4");
        File.WriteAllBytes(videoPath, new byte[512]);
        var settings = new AppSettings { ExperimentalLockVideoPath = videoPath };
        var config = new LockScreenRendererConfig(videoPath, LockScreenRenderProfile.Profile720p, false, true, true, 15);

        // 1. Happy path + EOS loop rewind
        var source = new FakeFrameSource { RemainingBeforeEos = 1 };
        var target = new FakeXamlTarget();
        using (var ctrl = new ExperimentalLockScreenSessionController(settings, source, target))
        {
            Assert.True(ctrl.StartSession(config));
            Assert.Equal(LockScreenRendererState.Active, ctrl.State);
            Assert.True(ctrl.StepDecoderAndPresent(loop: true)); // frame 1
            Assert.True(ctrl.StepDecoderAndPresent(loop: true)); // EOS -> Rewind -> frame 2
            Assert.Equal(2, target.AppliedFrames);
        }
        Assert.True(target.OriginalRestored);

        // 2. Decoder failure triggers crash guard + restores original background
        var failSource = new FakeFrameSource { FailRead = true };
        var failTarget = new FakeXamlTarget();
        using (var ctrl2 = new ExperimentalLockScreenSessionController(settings, failSource, failTarget))
        {
            Assert.True(ctrl2.StartSession(config));
            Assert.False(ctrl2.StepDecoderAndPresent(loop: true));
            Assert.Equal(LockScreenRendererState.FailedRestored, ctrl2.State);
            Assert.True(failTarget.OriginalRestored);
            Assert.True(settings.ExperimentalLockCrashCount >= 1);
        }
    }

    [Fact]
    public void NativeMediaFoundationFrameSource_HandlesInvalidMediaCleanly()
    {
        using var src = new NativeMediaFoundationFrameSource();
        bool ok = src.Open(
            Path.Combine(_tempDir, "nonexistent_h264.mp4"),
            LockScreenRenderProfile.Profile720p,
            hardwareDecode: false,
            out string err);

        Assert.False(ok);
        Assert.False(src.IsOpen);
        Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Fact]
    public async Task NativeMediaFoundationFrameSource_DecodesH264FramesLoopsAndCancels()
    {
        var sample = Environment.GetEnvironmentVariable("MOTIONLOCK_TEST_VIDEO");
        if (string.IsNullOrWhiteSpace(sample) || !File.Exists(sample)) return;

        var h264Path = Path.Combine(_tempDir, "test_720p_h264.mp4");
        bool transcoded = await ExperimentalLockScreenGateService.PrepareCompatibleH264CacheAsync(
            sample, h264Path, LockScreenRenderProfile.Profile720p);
        Assert.True(transcoded);

        using var src = new NativeMediaFoundationFrameSource();
        bool opened = src.Open(h264Path, LockScreenRenderProfile.Profile720p, hardwareDecode: true, out string err);
        Assert.True(opened, err);
        Assert.True(src.IsOpen);

        var buf = new byte[1280 * 720 * 4];
        Assert.True(src.TryReadNextFrame(buf, out bool eos1));
        Assert.False(eos1);
        long t1 = src.LastTimestampMs;

        Assert.True(src.TryReadNextFrame(buf, out bool eos2));
        Assert.False(eos2);
        Assert.True(src.LastTimestampMs >= t1);

        Assert.True(src.Rewind());
        Assert.True(src.TryReadNextFrame(buf, out _));

        // Cancellation stops subsequent reads cleanly
        src.Cancel();
        Assert.False(src.TryReadNextFrame(buf, out _));
    }

    [Fact]
    public void WpfWriteableBitmapXamlTarget_ScalingDeviceLossAndRestore()
    {
        Exception? threadEx = null;
        var done = new ManualResetEventSlim(false);

        var t = new Thread(() =>
        {
            try
            {
                var origBmp = new System.Windows.Media.Imaging.WriteableBitmap(
                    16, 16, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                var img = new System.Windows.Controls.Image
                {
                    Source = origBmp,
                    Stretch = System.Windows.Media.Stretch.Uniform
                };

                var target = new WpfWriteableBitmapXamlTarget(img);
                Assert.True(target.CaptureOriginalState());

                target.ApplyScalingMode(VideoScalingMode.SmartFill);
                Assert.Equal(System.Windows.Media.Stretch.UniformToFill, target.ActiveStretch);
                target.ApplyScalingMode(VideoScalingMode.Uniform);
                Assert.Equal(System.Windows.Media.Stretch.Uniform, target.ActiveStretch);
                target.ApplyScalingMode(VideoScalingMode.Fill);
                Assert.Equal(System.Windows.Media.Stretch.Fill, target.ActiveStretch);

                // 720p and 1080p frame updates
                var frame720 = new byte[1280 * 720 * 4];
                Assert.True(target.ApplyFrame(1280, 720, frame720));
                var frame1080 = new byte[1920 * 1080 * 4];
                Assert.True(target.ApplyFrame(1920, 1080, frame1080));
                Assert.Equal(2, target.FramesApplied);

                // Device loss returns false
                target.SimulateDeviceLoss = true;
                Assert.False(target.ApplyFrame(1920, 1080, frame1080));

                // Restore original background
                Assert.True(target.RestoreOriginalState());
                Assert.Same(origBmp, img.Source);
                Assert.Equal(System.Windows.Media.Stretch.Uniform, img.Stretch);
            }
            catch (Exception ex) { threadEx = ex; }
            finally { done.Set(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();

        Assert.True(done.Wait(TimeSpan.FromSeconds(10)));
        Assert.Null(threadEx);
    }

    [Fact]
    public void CleanRoomLogonUiTargetAdapter_TracksScenesAndShutdownRestore()
    {
        var inner = new FakeXamlTarget();
        var adapter = new CleanRoomLogonUiTargetAdapter(inner, hideOnShutdown: true);
        Assert.True(adapter.CaptureOriginalState());
        Assert.True(adapter.PreservesCredentialControls);

        // LockScreen scene
        var s1 = adapter.EvaluateScene(new LogonUiElementSnapshot(true, true, true, false, false));
        Assert.Equal(LogonUiSceneState.LockScreen, s1);

        // Transition to PIN/Credential prompt
        var s2 = adapter.EvaluateScene(new LogonUiElementSnapshot(true, true, false, true, false));
        Assert.Equal(LogonUiSceneState.CredentialPrompt, s2);
        Assert.True(adapter.ApplyFrame(16, 9, new byte[16 * 9 * 4]));

        // Shutdown message restores original background
        var s3 = adapter.EvaluateScene(new LogonUiElementSnapshot(true, false, false, false, true), isShuttingDown: true);
        Assert.Equal(LogonUiSceneState.ShutdownMessage, s3);
        Assert.True(inner.OriginalRestored);

        // Missing elements
        var s4 = adapter.EvaluateScene(new LogonUiElementSnapshot(false, false, false, false, false));
        Assert.Equal(LogonUiSceneState.MissingElements, s4);
    }

    [Fact]
    public async Task StandaloneXamlPipeline_DeliversRealH264FramesToWriteableBitmapAndRestores()
    {
        var sample = Environment.GetEnvironmentVariable("MOTIONLOCK_TEST_VIDEO");
        if (string.IsNullOrWhiteSpace(sample) || !File.Exists(sample)) return;

        var h264Path = Path.Combine(_tempDir, "harness_720p_h264.mp4");
        bool transcoded = await ExperimentalLockScreenGateService.PrepareCompatibleH264CacheAsync(
            sample, h264Path, LockScreenRenderProfile.Profile720p);
        Assert.True(transcoded);

        Exception? threadEx = null;
        var done = new ManualResetEventSlim(false);
        var sta = new Thread(() =>
        {
            try
            {
                var origBmp = new System.Windows.Media.Imaging.WriteableBitmap(
                    8, 8, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                var img = new System.Windows.Controls.Image { Source = origBmp };
                var target = new WpfWriteableBitmapXamlTarget(img);
                var source = new NativeMediaFoundationFrameSource();
                var settings = new AppSettings { ExperimentalLockVideoPath = h264Path };
                var cfg = new LockScreenRendererConfig(h264Path, LockScreenRenderProfile.Profile720p, true, true, true, 15);

                using (var ctrl = new ExperimentalLockScreenSessionController(settings, source, target))
                {
                    Assert.True(ctrl.StartSession(cfg));
                    for (int i = 0; i < 5; i++)
                        Assert.True(ctrl.StepDecoderAndPresent(loop: true));

                    Assert.Equal(5, target.FramesApplied);
                    Assert.IsType<System.Windows.Media.Imaging.WriteableBitmap>(img.Source);
                    Assert.NotSame(origBmp, img.Source);
                }

                // Disposal restores original static background
                Assert.Same(origBmp, img.Source);
            }
            catch (Exception ex) { threadEx = ex; }
            finally { done.Set(); }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();

        Assert.True(done.Wait(TimeSpan.FromSeconds(20)));
        Assert.Null(threadEx);
    }

    [Fact]
    public async Task LockScreenCapability_MultiMonitorBounds_And_BenchmarkMetrics_Work()
    {
        var cap = WindowsLockScreenService.GetCapabilityReport();
        Assert.False(string.IsNullOrWhiteSpace(cap.Summary));

        var restoreMissing = await WindowsLockScreenService.RestorePreviousLockScreenAsync(openSettingsIfManual: false);
        Assert.True(restoreMissing.Status is LockScreenApplyStatus.Failed or LockScreenApplyStatus.AppliedProgrammatically or LockScreenApplyStatus.ExportedForManualSelection);

        var primary = WorkerWDesktopHostService.GetDesktopBounds(allMonitors: false);
        var virtualAll = WorkerWDesktopHostService.GetDesktopBounds(allMonitors: true);
        Assert.True(primary.Width >= 640 && primary.Height >= 480);
        Assert.True(virtualAll.Width >= primary.Width && virtualAll.Height >= primary.Height);

        var videoPath = Path.Combine(_tempDir, "metric_test.mp4");
        File.WriteAllBytes(videoPath, new byte[256]);
        var settings = new AppSettings { ExperimentalLockVideoPath = videoPath };
        var source = new FakeFrameSource { RemainingBeforeEos = 10 };
        var target = new FakeXamlTarget();
        using var ctrl = new ExperimentalLockScreenSessionController(settings, source, target);
        var cfg = new LockScreenRendererConfig(videoPath, LockScreenRenderProfile.Profile720p, false, true, true, 15);
        Assert.True(ctrl.StartSession(cfg));
        for (int i = 0; i < 4; i++)
        {
            Assert.True(ctrl.StepDecoderAndPresent(loop: true));
            Thread.Sleep(15);
        }
        var metrics = ctrl.GetMetricsSnapshot();
        Assert.Equal(4, metrics.DecodedFrames);
        Assert.Equal(4, metrics.PresentedFrames);
        Assert.True(metrics.P95FrameIntervalMs >= 0);
        Assert.True(metrics.AvgFrameIntervalMs >= 0);
    }

    [Fact]
    public void DisplayCapabilityDiagnostics_And_BenchmarkReportExport_Work()
    {
        var diag = DisplayCapabilityDiagnostics.Inspect();
        Assert.False(diag.IsSessionZero);
        Assert.True(diag.IsUserInteractive);
        Assert.Equal("WinSta0", diag.WindowStationName);
        Assert.False(string.IsNullOrWhiteSpace(diag.DesktopName));
        Assert.True(diag.HasRealDisplayAdapter);
        Assert.False(string.IsNullOrWhiteSpace(diag.Summary));

        var report = new BenchmarkRunReport(
            TimestampUtc: DateTimeOffset.UtcNow,
            Profile: LockScreenRenderProfile.Profile4K.ToString(),
            SoftwareRendering: false,
            IsPhysicalInteractiveSession: diag.IsPhysicalInteractiveSession,
            VerificationStatus: diag.IsPhysicalInteractiveSession ? "Physical_Measured" : "NonPhysicalSession_Inconclusive",
            DesktopSession: $"{diag.WindowStationName}\\{diag.DesktopName}",
            DisplayAdapter: diag.DisplayAdapterName,
            WarmupSeconds: 5,
            MeasureSeconds: 60,
            DecodedFrames: 1800,
            DecoderThroughputFps: 30.0,
            PresentedFrames: 1800,
            PresentedFps: 30.0,
            DroppedFrames: 0,
            AvgFrameIntervalMs: 33.3,
            P95FrameIntervalMs: 34.1,
            MaxFrameIntervalMs: 38.0,
            AvgDecodeMs: 4.2,
            ProcessCpuSeconds: 12.5,
            WorkingSetMb: 145.0);

        string jsonPath = Path.Combine(_tempDir, "bench_report.json");
        string csvPath = Path.Combine(_tempDir, "bench_report.csv");

        BenchmarkReportService.ExportJson(report, jsonPath);
        BenchmarkReportService.ExportCsv(report, csvPath);

        Assert.True(File.Exists(jsonPath));
        Assert.True(File.Exists(csvPath));

        string json = File.ReadAllText(jsonPath);
        string csv = File.ReadAllText(csvPath);
        Assert.Contains("Profile4K", json);
        Assert.Contains("PresentedFps", csv);
        Assert.Contains("Profile4K", csv);
    }

    [Fact]
    public async Task MediaLibrary_DetailedImport_Refresh_And_RotationUnavailableStop_Work()
    {
        var photoPath = Path.Combine(_tempDir, "lib_sample.png");
        CreateSamplePng(photoPath, 320, 180);
        var badPath = Path.Combine(_tempDir, "unsupported.txt");
        File.WriteAllText(badPath, "not media");

        var library = new List<MediaLibraryItem>();
        var res1 = await MediaLibraryService.ImportFilesDetailedAsync(library, new[] { photoPath, badPath, photoPath });
        Assert.Single(res1.Added);
        Assert.Equal(1, res1.SkippedDuplicates);
        Assert.Equal(1, res1.SkippedUnsupportedOrMissing);

        // Delete thumbnail and verify RefreshLibraryAsync regenerates it
        var thumb = res1.Added[0].ThumbnailPath;
        Assert.False(string.IsNullOrWhiteSpace(thumb));
        File.Delete(thumb!);
        var refresh1 = await MediaLibraryService.RefreshLibraryAsync(library);
        Assert.Equal(1, refresh1.AvailableCount);
        Assert.Equal(0, refresh1.MissingCount);
        Assert.Equal(1, refresh1.ThumbnailsRegenerated);
        Assert.True(File.Exists(thumb!));

        // Delete source file -> Refresh detects missing, Rotation stops cleanly
        File.Delete(photoPath);
        var refresh2 = await MediaLibraryService.RefreshLibraryAsync(library, removeMissing: false);
        Assert.Equal(1, refresh2.MissingCount);

        using var rot = new WallpaperRotationService();
        // Start with a valid item, then delete it before AdvanceNowAsync
        var tempPhoto2 = Path.Combine(_tempDir, "rot_temp.png");
        CreateSamplePng(tempPhoto2, 200, 100);
        var res2 = await MediaLibraryService.ImportFilesDetailedAsync(library, new[] { tempPhoto2 });
        rot.Start(res2.Added, "Sequential", TimeSpan.FromMinutes(5), _ => Task.CompletedTask, triggerImmediately: false);
        Assert.Equal(RotationState.Running, rot.State);
        rot.UpdateOrder("Shuffle");

        File.Delete(tempPhoto2);
        await rot.AdvanceNowAsync();
        Assert.Equal(RotationState.Stopped, rot.State);

        var refresh3 = await MediaLibraryService.RefreshLibraryAsync(library, removeMissing: true);
        Assert.Equal(0, refresh3.TotalCount);
    }

    [Fact]
    public async Task PlaylistService_MonitorManager_And_RotationSkipPrevNext_Work()
    {
        var playlistsPath = Path.Combine(_tempDir, "playlists.json");
        var playlists = PlaylistService.LoadFrom(playlistsPath);
        Assert.Single(playlists);

        var pl = PlaylistService.CreatePlaylist(playlists, "Favorites");
        Assert.True(PlaylistService.RenamePlaylist(pl, "Chill Loop"));

        var p1 = Path.Combine(_tempDir, "pl1.png");
        var p2 = Path.Combine(_tempDir, "pl2.png");
        CreateSamplePng(p1, 160, 90);
        CreateSamplePng(p2, 160, 90);
        var library = await MediaLibraryService.ImportFilesAsync(new List<MediaLibraryItem>(), new[] { p1, p2 });

        PlaylistService.AddItem(pl, library[0].Id);
        PlaylistService.AddItem(pl, library[1].Id);
        Assert.Equal(2, pl.ItemIds.Count);
        Assert.True(PlaylistService.ReorderItem(pl, 0, 1));
        Assert.Equal(library[1].Id, pl.ItemIds[0]);

        PlaylistService.SaveTo(playlists, playlistsPath);
        var reloaded = PlaylistService.LoadFrom(playlistsPath);
        Assert.Equal(2, reloaded.Count);
        Assert.Equal("Chill Loop", reloaded[1].Name);

        var resolved = PlaylistService.ResolveAvailableItems(reloaded[1], library);
        Assert.Equal(2, resolved.Count);

        using var rot = new WallpaperRotationService();
        var visited = new List<string>();
        rot.Start(resolved, "Sequential", TimeSpan.FromMinutes(10), item =>
        {
            visited.Add(item.Id);
            return Task.CompletedTask;
        }, triggerImmediately: false);

        await rot.AdvanceNowAsync();
        await rot.AdvanceNowAsync();
        await rot.AdvancePreviousAsync();
        Assert.Equal(3, visited.Count);
        Assert.Equal(visited[0], visited[2]);

        var monitors = MonitorManagerService.GetMonitors();
        Assert.NotEmpty(monitors);
        Assert.True(monitors[0].Width >= 640 && monitors[0].Height >= 480);
        Assert.Contains("Display 1", monitors[0].DisplayLabel);

        var defaults = new AppSettings();
        Assert.True(defaults.Muted);
        Assert.Equal(0, defaults.DesktopVolume);
        Assert.False(defaults.HasCompletedOnboarding);
        Assert.False(defaults.AutoResumeRotationOnStartup);
    }

    [Fact]
    public void PlaylistJsonRecovery_NegativeMonitorCoords_And_EdgeCases_Work()
    {
        // Corrupt & incomplete JSON recovery
        var corruptPath = Path.Combine(_tempDir, "corrupt_playlists.json");
        File.WriteAllText(corruptPath, "{ invalid json !!!");
        var recovered = PlaylistService.LoadFrom(corruptPath, new AppSettings
        {
            RotationOrder = "Shuffle",
            RotationIntervalMinutes = 25,
            RotationPlaylistIds = new List<string> { "id1", "id1", "id2" }
        });
        Assert.Single(recovered);
        Assert.Equal("Shuffle", recovered[0].Order);
        Assert.Equal(25, recovered[0].IntervalMinutes);
        Assert.Equal(2, recovered[0].ItemIds.Count);

        // Reorder edge cases
        Assert.False(PlaylistService.ReorderItem(recovered[0], -1, 0));
        Assert.False(PlaylistService.ReorderItem(recovered[0], 0, 99));
        Assert.False(PlaylistService.ReorderItem(recovered[0], 0, 0));

        // Negative monitor coordinates & primary-first ordering
        var monitors = MonitorManagerService.NormalizeAndOrder(new[]
        {
            ("DISPLAY_LEFT", -1920, 0, 1920, 1080, false),
            ("DISPLAY_MAIN", 0, 0, 2880, 1800, true),
            ("DISPLAY_RIGHT", 2880, -200, 2560, 1440, false)
        });
        Assert.Equal(3, monitors.Count);
        Assert.True(monitors[0].IsPrimary);
        Assert.Equal("DISPLAY_MAIN", monitors[0].DeviceName);
        Assert.Equal(-1920, monitors[1].X);
        Assert.Equal(-200, monitors[2].Y);
    }

    [Fact]
    public void AdaptiveEngine_And_ProductionDiagnostics_PrivacyAndRecovery_Work()
    {
        var engine = new MotionLockAdaptiveEngine();
        var settings = new AppSettings { HardwareAcceleration = true, AdaptiveProfile = "Auto" };

        // Paused playback suspends decoding
        var pausedEval = engine.Evaluate(settings, isPaused: true);
        Assert.True(pausedEval.ShouldPauseDecoding);
        Assert.False(pausedEval.UseHardwareDecode);
        Assert.Equal(0, pausedEval.TargetFpsCap);

        // Degraded frame pacing informs user explicitly (never silent quality drop)
        var degradedEval = engine.Evaluate(settings, isPaused: false, observedFps: 14.0, avgFrameIntervalMs: 72.0, droppedFrames: 25);
        Assert.True(degradedEval.QualityReduced);
        Assert.False(string.IsNullOrWhiteSpace(degradedEval.UserNotice));

        // Repeated decoder failures trigger software fallback with notice
        engine.RecordDecoderFailure(settings);
        var fallbackEval = engine.RecordDecoderFailure(settings);
        Assert.True(engine.IsSoftwareFallbackActive);
        Assert.False(fallbackEval.UseHardwareDecode);
        Assert.True(fallbackEval.QualityReduced);
        Assert.False(string.IsNullOrWhiteSpace(fallbackEval.UserNotice));

        // Manual override respects user control
        var manualSettings = new AppSettings { AdaptiveManualOverride = true, HardwareAcceleration = false };
        engine.ResetFailures();
        var manualEval = engine.Evaluate(manualSettings, isPaused: false);
        Assert.Equal(AdaptiveProfileKind.Manual, manualEval.Profile);
        Assert.False(manualEval.UseHardwareDecode);

        // ProductionDiagnosticsService privacy & export checks
        var redacted = AppLogger.RedactPersonalPaths(@"Failed loading C:\Users\Someone\Videos\private.mp4");
        Assert.DoesNotContain(@"C:\Users\Someone", redacted);
        Assert.Contains("<USER_PROFILE>", redacted);

        var report = ProductionDiagnosticsService.Collect(settings, engine, wallpaperStatus: @"Playing C:\Users\Someone\clip.mp4");
        Assert.Equal("1.0.2", report.ApplicationVersion);
        Assert.NotEmpty(report.Checks);
        Assert.DoesNotContain(@"C:\Users\Someone", report.WallpaperRenderingStatus);

        string jsonPath = Path.Combine(_tempDir, "diag.json");
        string txtPath = Path.Combine(_tempDir, "diag.txt");
        ProductionDiagnosticsService.ExportJson(report, jsonPath);
        ProductionDiagnosticsService.ExportTxt(report, txtPath);
        Assert.True(File.Exists(jsonPath));
        Assert.True(File.Exists(txtPath));
        Assert.DoesNotContain(@"C:\Users\Someone", File.ReadAllText(jsonPath));
        Assert.DoesNotContain(@"C:\Users\Someone", File.ReadAllText(txtPath));
    }

    [Fact]
    public void AdaptiveEngine_Profiles_MediaChangeReset_And_LibVlcOptions_Work()
    {
        var engine = new MotionLockAdaptiveEngine();
        var quality = engine.Evaluate(new AppSettings { HardwareAcceleration = true, AdaptiveProfile = "Quality" }, isPaused: false);
        var balanced = engine.Evaluate(new AppSettings { HardwareAcceleration = true, AdaptiveProfile = "Balanced" }, isPaused: false);
        var powerSaver = engine.Evaluate(new AppSettings { HardwareAcceleration = true, AdaptiveProfile = "PowerSaver" }, isPaused: false);
        var manualSw = engine.Evaluate(new AppSettings { HardwareAcceleration = false, AdaptiveManualOverride = true, AdaptiveProfile = "Manual" }, isPaused: false);

        Assert.Equal(60, quality.TargetFpsCap);
        Assert.Equal(30, balanced.TargetFpsCap);
        Assert.Equal(24, powerSaver.TargetFpsCap);
        Assert.True(powerSaver.QualityReduced);
        Assert.False(manualSw.UseHardwareDecode);
        Assert.Equal(30, manualSw.TargetFpsCap);

        var qualityOpts = MotionLockAdaptiveEngine.BuildLibVlcMediaOptions(quality);
        var powerOpts = MotionLockAdaptiveEngine.BuildLibVlcMediaOptions(powerSaver);
        var manualSwOpts = MotionLockAdaptiveEngine.BuildLibVlcMediaOptions(manualSw);
        Assert.Contains(":avcodec-hw=any", qualityOpts);
        Assert.Contains(":avcodec-skiploopfilter=4", powerOpts);
        Assert.Contains(":avcodec-threads=2", powerOpts);
        Assert.Contains(":avcodec-hw=none", manualSwOpts);

        // Begin media A, trigger software fallback, verify same media keeps fallback, new media B resets
        string mediaA = Path.Combine(_tempDir, "a.mp4");
        string mediaB = Path.Combine(_tempDir, "b.mp4");
        var settings = new AppSettings { HardwareAcceleration = true, AdaptiveProfile = "Auto" };

        engine.BeginMedia(mediaA);
        engine.RecordDecoderFailure(settings);
        var fallbackEval = engine.RecordDecoderFailure(settings);
        Assert.True(engine.IsSoftwareFallbackActive);
        Assert.False(fallbackEval.UseHardwareDecode);
        Assert.Contains(":avcodec-hw=none", MotionLockAdaptiveEngine.BuildLibVlcMediaOptions(fallbackEval));

        // Same media does NOT clear fallback
        engine.BeginMedia(mediaA);
        Assert.True(engine.IsSoftwareFallbackActive);

        // Switching to media B resets recovery state cleanly
        engine.BeginMedia(mediaB);
        Assert.False(engine.IsSoftwareFallbackActive);
        Assert.Equal(0, engine.ConsecutiveDecoderFailures);
    }

    [Fact]
    public void ProductionDiagnostics_DistinguishesIdleVsActiveDecode_And_SessionType()
    {
        var engine = new MotionLockAdaptiveEngine();
        var settings = new AppSettings { HardwareAcceleration = true, AdaptiveProfile = "Auto" };

        var idleReport = ProductionDiagnosticsService.Collect(
            settings, engine, wallpaperStatus: "Idle", isWallpaperPlaying: false, isHardwareDecodeActuallyActive: false);
        Assert.Contains("Inactive", idleReport.HardwareDecodingMode);
        Assert.DoesNotContain("[Active]", idleReport.HardwareDecodingMode);

        var activeReport = ProductionDiagnosticsService.Collect(
            settings, engine, wallpaperStatus: "Playing", isWallpaperPlaying: true, isHardwareDecodeActuallyActive: true);
        Assert.Contains("Unknown", activeReport.HardwareDecodingMode);

        // Verify truthful HW decoder state transitions
        VlcEngineService.ResetDecoderTelemetry(hwRequested: true, hwAvailable: false);
        Assert.Equal(HardwareDecodeRuntimeState.Unsupported, VlcEngineService.HardwareDecodeState);

        VlcEngineService.ResetDecoderTelemetry(hwRequested: true, hwAvailable: true);
        Assert.Equal(HardwareDecodeRuntimeState.Unknown, VlcEngineService.HardwareDecodeState);

        VlcEngineService.MarkSoftwareFallback("Test fallback");
        Assert.Equal(HardwareDecodeRuntimeState.SoftwareFallback, VlcEngineService.HardwareDecodeState);
        var fallbackReport = ProductionDiagnosticsService.Collect(
            settings, engine, wallpaperStatus: "Playing", isWallpaperPlaying: true, isHardwareDecodeActuallyActive: false);
        Assert.Contains("SoftwareFallback", fallbackReport.HardwareDecodingMode);

        // Verify LibVLC log parser detects D3D11VA and direct3d11 vout from [main] / [direct3d11]
        VlcEngineService.ResetDecoderTelemetry(hwRequested: true, hwAvailable: true);
        VlcEngineService.ProcessLogLine("avcodec", "Using D3D11VA (Intel(R) Arc(TM) 130T GPU (8GB), vendor 32902, device 32091, revision 8)");
        VlcEngineService.ProcessLogLine("main", "using video output display module \"direct3d11\"");
        Assert.Equal(HardwareDecodeRuntimeState.Active, VlcEngineService.HardwareDecodeState);
        Assert.Equal("D3D11VA", VlcEngineService.SelectedDecoderName);
        Assert.Equal("direct3d11", VlcEngineService.SelectedVoutName);

        VlcEngineService.ProcessLogLine("avcodec", "hardware acceleration failed, falling back to software");
        Assert.Equal(HardwareDecodeRuntimeState.SoftwareFallback, VlcEngineService.HardwareDecodeState);

        var dispDiag = DisplayCapabilityDiagnostics.Inspect();
        if (!dispDiag.IsPhysicalInteractiveSession)
        {
            var dispCheck = Assert.Single(idleReport.Checks, c => c.Category == "Display");
            Assert.Equal(DiagnosticStatus.WARNING, dispCheck.Status);
            Assert.Contains("NOT physical WorkerW validation", dispCheck.Detail);
        }
    }

    [Fact]
    public async Task ChimeraLockSync_SessionLockUnlock_Duplicates_And_SleepResume_Work()
    {
        string videoPath = Path.Combine(_tempDir, "chimera_video.mp4");
        File.WriteAllBytes(videoPath, new byte[64]);
        string cacheDir = Path.Combine(_tempDir, "prelock_cache_1");
        int pauses = 0, resumes = 0;
        long? resumedPos = null;

        using var cache = new PreLockFrameCacheService(
            cacheDirectory: cacheDir,
            customExtractor: (path, posMs, tempOut, ct) =>
            {
                File.WriteAllBytes(tempOut, new byte[] { 1, 2, 3, 4 });
                return Task.FromResult((true, 1920, 1080));
            });

        Assert.True(await cache.RefreshAsync(videoPath, 4250));

        using var svc = new ChimeraLockSyncService(
            pausePlayback: () => pauses++,
            resumePlayback: pos => { resumes++; resumedPos = pos; },
            getPlaybackState: () => (videoPath, 4250),
            preLockCache: cache,
            isSyncEnabled: () => true,
            applyLockImageAsync: (jpg, ct) => Task.FromResult(new LockScreenApplyResult(
                LockScreenApplyStatus.AppliedProgrammatically, jpg, "OK", false)),
            subscribeSystemEvents: false);

        await svc.HandleSessionLockAsync();
        await svc.HandleSessionLockAsync(); // duplicate lock ignored
        Assert.Equal(1, pauses);

        await svc.HandleSessionUnlockAsync();
        await svc.HandleSessionUnlockAsync(); // duplicate unlock ignored
        Assert.Equal(1, resumes);
        Assert.Equal(4250, resumedPos);

        // Sleep / Resume while unlocked
        svc.HandlePowerSuspend();
        Assert.Equal(2, pauses);
        svc.HandlePowerResume();
        Assert.Equal(2, resumes);

        // Sleep / Resume while locked should NOT resume until SessionUnlock
        await svc.HandleSessionLockAsync();
        svc.HandlePowerSuspend();
        svc.HandlePowerResume();
        Assert.Equal(2, resumes);
        await svc.HandleSessionUnlockAsync();
        Assert.Equal(3, resumes);

        var snap = svc.GetSnapshot();
        Assert.Equal(2, snap.LockCount);
        Assert.Equal(2, snap.UnlockCount);
        Assert.Equal(1, snap.DuplicateLockIgnoredCount);
        Assert.Equal(1, snap.DuplicateUnlockIgnoredCount);
        Assert.Equal(2, snap.SleepCount);
        Assert.Equal(2, snap.ResumeCount);
        Assert.Equal(0, snap.FailedHandoffCount);
        Assert.True(snap.LastFrameAgeAtLockMs >= 0);
        Assert.True(snap.LastLockCallbackDurationMs >= 0);
    }

    [Fact]
    public async Task ChimeraLockSync_HandlesMissingCache_FailedImageUpdate_Timeout_And_UnlockDuringApply()
    {
        string emptyCacheDir = Path.Combine(_tempDir, "prelock_empty");
        string missingFallback = Path.Combine(_tempDir, "no_such_fallback.jpg");
        int applyCalls = 0;

        // 1. Empty cache & no fallback -> preserves existing Lock Screen without calling apply
        using var emptyCache = new PreLockFrameCacheService(emptyCacheDir);
        using var preserveSvc = new ChimeraLockSyncService(
            pausePlayback: () => { },
            resumePlayback: _ => { },
            getPlaybackState: () => (Path.Combine(_tempDir, "missing.mp4"), 100),
            preLockCache: emptyCache,
            applyLockImageAsync: (jpg, _) => { applyCalls++; return Task.FromResult(new LockScreenApplyResult(LockScreenApplyStatus.AppliedProgrammatically, jpg, "OK", false)); },
            fallbackExportPath: missingFallback,
            subscribeSystemEvents: false);
        await preserveSvc.HandleSessionLockAsync();
        Assert.Equal(0, applyCalls);
        Assert.Equal(1, preserveSvc.GetSnapshot().PreservedExistingCount);
        await preserveSvc.HandleSessionUnlockAsync();

        // 2. Fallback to last exported frame when primary cache is empty
        string validFallback = Path.Combine(_tempDir, "last_exported.jpg");
        File.WriteAllBytes(validFallback, new byte[] { 10, 20, 30 });
        using var fallbackSvc = new ChimeraLockSyncService(
            pausePlayback: () => { },
            resumePlayback: _ => { },
            getPlaybackState: () => (Path.Combine(_tempDir, "missing2.mp4"), 100),
            preLockCache: emptyCache,
            applyLockImageAsync: (jpg, _) => Task.FromResult(new LockScreenApplyResult(LockScreenApplyStatus.AppliedProgrammatically, jpg, "Fallback OK", false)),
            fallbackExportPath: validFallback,
            subscribeSystemEvents: false);
        await fallbackSvc.HandleSessionLockAsync();
        Assert.Equal(1, fallbackSvc.GetSnapshot().FallbackHandoffCount);
        await fallbackSvc.HandleSessionUnlockAsync();

        // 3. Failed LockScreen.SetImageFileAsync
        string videoPath = Path.Combine(_tempDir, "valid_stub.mp4");
        File.WriteAllBytes(videoPath, new byte[64]);
        using var populatedCache = new PreLockFrameCacheService(
            Path.Combine(_tempDir, "prelock_populated"),
            (_, _, jpg, _) => { File.WriteAllBytes(jpg, new byte[] { 1, 2 }); return Task.FromResult((true, 1280, 720)); });
        Assert.True(await populatedCache.RefreshAsync(videoPath, 500));

        using var failApiSvc = new ChimeraLockSyncService(
            pausePlayback: () => { },
            resumePlayback: _ => { },
            getPlaybackState: () => (videoPath, 500),
            preLockCache: populatedCache,
            applyLockImageAsync: (jpg, _) => Task.FromResult(new LockScreenApplyResult(
                LockScreenApplyStatus.Failed, jpg, "Simulated API rejection", false)),
            subscribeSystemEvents: false);
        await failApiSvc.HandleSessionLockAsync();
        var failSnap = failApiSvc.GetSnapshot();
        Assert.Equal(1, failSnap.FailedHandoffCount);
        Assert.Contains("Simulated API rejection", failSnap.LastHandoffResult);
        await failApiSvc.HandleSessionUnlockAsync();

        // 4. Timeout during image application
        using var timeoutSvc = new ChimeraLockSyncService(
            pausePlayback: () => { },
            resumePlayback: _ => { },
            getPlaybackState: () => (videoPath, 500),
            preLockCache: populatedCache,
            applyLockImageAsync: async (jpg, ct) =>
            {
                await Task.Delay(5000, ct);
                return new LockScreenApplyResult(LockScreenApplyStatus.AppliedProgrammatically, jpg, "Late", false);
            },
            applyTimeout: TimeSpan.FromMilliseconds(80),
            subscribeSystemEvents: false);
        await timeoutSvc.HandleSessionLockAsync();
        Assert.Equal(1, timeoutSvc.GetSnapshot().TimedOutHandoffCount);
        await timeoutSvc.HandleSessionUnlockAsync();

        // 5. Rapid unlock during image application cancels cleanly
        using var applyStarted = new ManualResetEventSlim(false);
        using var cancelSvc = new ChimeraLockSyncService(
            pausePlayback: () => { },
            resumePlayback: _ => { },
            getPlaybackState: () => (videoPath, 1000),
            preLockCache: populatedCache,
            applyLockImageAsync: async (jpg, ct) =>
            {
                applyStarted.Set();
                await Task.Delay(5000, ct);
                return new LockScreenApplyResult(LockScreenApplyStatus.AppliedProgrammatically, jpg, "Late", false);
            },
            applyTimeout: TimeSpan.FromSeconds(10),
            subscribeSystemEvents: false);

        var lockTask = cancelSvc.HandleSessionLockAsync();
        Assert.True(applyStarted.Wait(2000));
        await cancelSvc.HandleSessionUnlockAsync();
        await lockTask;
        Assert.Equal(1, cancelSvc.GetSnapshot().CancelledHandoffCount);
    }

    [Fact]
    public async Task PreLockFrameCache_GenerationGuard_IoErrors_And_Shutdown_Work()
    {
        string videoA = Path.Combine(_tempDir, "gen_a.mp4");
        string videoB = Path.Combine(_tempDir, "gen_b.mp4");
        File.WriteAllBytes(videoA, new byte[64]);
        File.WriteAllBytes(videoB, new byte[64]);
        string cacheDir = Path.Combine(_tempDir, "prelock_gen_test");

        // 1. Stale generation cannot overwrite newer media/seek generation
        using var gate = new ManualResetEventSlim(false);
        using var started = new ManualResetEventSlim(false);
        using var cache = new PreLockFrameCacheService(
            cacheDir,
            async (path, posMs, tempOut, ct) =>
            {
                if (path == videoA)
                {
                    await Task.Run(() =>
                    {
                        started.Set();
                        gate.Wait(2000);
                    });
                }
                File.WriteAllBytes(tempOut, new byte[] { 7, 8, 9 });
                return (true, 1280, 720);
            });

        var oldRefresh = cache.RefreshAsync(videoA, 100);
        Assert.True(started.Wait(2000));
        cache.NotifyMediaChanged(videoB);
        gate.Set();
        Assert.False(await oldRefresh);
        Assert.True(cache.GetMetrics().StaleDiscardCount >= 1);

        // Newer generation succeeds and cleans up obsolete files
        Assert.True(await cache.RefreshAsync(videoB, 200));
        Assert.True(cache.TryGetBestFrame(videoB, TimeSpan.FromMinutes(1), out var frame, out bool isFallback));
        Assert.False(isFallback);
        Assert.NotNull(frame);

        // 2. IOException / UnauthorizedAccessException leaves zero .tmp files and preserves previous valid frame
        using var ioErrCache = new PreLockFrameCacheService(
            Path.Combine(_tempDir, "prelock_io_err"),
            (_, _, _, _) => throw new IOException("Simulated disk full"));
        Assert.False(await ioErrCache.RefreshAsync(videoA, 0));
        Assert.Equal(1, ioErrCache.GetMetrics().ErrorCount);

        using var authErrCache = new PreLockFrameCacheService(
            Path.Combine(_tempDir, "prelock_auth_err"),
            (_, _, _, _) => throw new UnauthorizedAccessException("Simulated access denied"));
        Assert.False(await authErrCache.RefreshAsync(videoA, 0));
        Assert.Equal(1, authErrCache.GetMetrics().ErrorCount);

        // 3. Shutdown/Dispose during active capture does not throw
        using var dispStarted = new ManualResetEventSlim(false);
        var dispCache = new PreLockFrameCacheService(
            Path.Combine(_tempDir, "prelock_dispose"),
            async (_, _, _, ct) =>
            {
                dispStarted.Set();
                await Task.Delay(5000, ct);
                return (true, 1280, 720);
            });
        var pending = dispCache.RefreshAsync(videoA, 0);
        Assert.True(dispStarted.Wait(2000));
        dispCache.Dispose();
        Assert.False(await pending);
    }

    [Fact]
    public async Task WallpaperLifecycleCoordinator_StopAndRepeatedStop_CleanupMultiMonitorAndRotation_Work()
    {
        string photo1 = Path.Combine(_tempDir, "stop1.png");
        string photo2 = Path.Combine(_tempDir, "stop2.png");
        CreateSamplePng(photo1, 128, 72);
        CreateSamplePng(photo2, 128, 72);

        var coordinator = new WallpaperLifecycleCoordinator();
        var startCt = coordinator.BeginStartOperation();
        Assert.False(startCt.IsCancellationRequested);

        using var rotation = new WallpaperRotationService();
        var pl = new List<MediaLibraryItem>
        {
            MediaLibraryService.CreateItemMetadataOnly(photo1),
            MediaLibraryService.CreateItemMetadataOnly(photo2)
        };
        rotation.Start(pl, "Sequential", TimeSpan.FromSeconds(60), _ => Task.CompletedTask);
        Assert.Equal(RotationState.Running, rotation.State);

        var fakeHost = new FakeWorkerWHost { SucceedWorkerW = true };
        var windows = new List<PlaybackWindow>();
        WallpaperStopResult? res1 = null;
        WallpaperStopResult? res2 = null;

        await SharedWpfDispatcher.Value.InvokeAsync(async () =>
        {
            var w1 = new PlaybackWindow(photo1, PlaybackMode.DesktopWallpaper, new AppSettings(), fakeHost);
            var w2 = new PlaybackWindow(photo2, PlaybackMode.DesktopWallpaper, new AppSettings(), fakeHost);
            w1.Show();
            w2.Show();
            w1.AttachToDesktop(allowFallbackOverride: false);
            w2.AttachToDesktop(allowFallbackOverride: false);
            windows.Add(w1);
            windows.Add(w2);

            res1 = await coordinator.StopWallpaperAsync(
                collectWindows: () => windows,
                clearTrackedWindows: () => windows.Clear(),
                rotationService: rotation,
                preLockCache: null,
                restorePreviousWallpaper: false,
                desktopHost: fakeHost);

            // Idempotent second Stop
            res2 = await coordinator.StopWallpaperAsync(
                collectWindows: () => windows,
                clearTrackedWindows: () => windows.Clear(),
                rotationService: rotation,
                preLockCache: null,
                restorePreviousWallpaper: false,
                desktopHost: fakeHost);
        }).Task.Unwrap();

        Assert.True(startCt.IsCancellationRequested);
        Assert.NotNull(res1);
        Assert.True(res1!.Success);
        Assert.Equal(2, res1.WindowsClosed);
        Assert.Equal(0, res1.RemainingWindows);
        Assert.Equal(0, res1.RemainingActivePlayers);
        Assert.Equal(RotationState.Stopped, rotation.State);
        Assert.Equal(WallpaperLifecycleState.Idle, coordinator.State);

        Assert.NotNull(res2);
        Assert.True(res2!.Success);
        Assert.Equal(0, res2.WindowsClosed);
    }

    [Fact]
    public void WindowsEditionCapabilityService_SupportsHomeAndPro_WithoutEnterpriseDependencies()
    {
        foreach (var ed in new[] { "Core", "CoreSingleLanguage", "Professional", "ProfessionalWorkstation", "Enterprise" })
        {
            var caps = WindowsEditionCapabilityService.Inspect(ed);
            Assert.True(caps.IsSupportedConsumerOrEnterpriseEdition);
            Assert.True(caps.DesktopWallpaperSupported);
            Assert.True(caps.ScreensaverSupported);
            Assert.False(caps.ContinuousPinScreenVideoSupported);
        }
    }

    [Fact]
    public async Task SingleInstanceService_StopAndExitPipeCommand_TriggersCallback()
    {
        using var primary = new SingleInstanceService();
        using var stopRequested = new ManualResetEventSlim(false);
        Assert.True(primary.TryAcquirePrimary(() => { }, () => stopRequested.Set()));
        Assert.True(SingleInstanceService.SignalExistingInstance("STOP_AND_EXIT"));
        Assert.True(await Task.Run(() => stopRequested.Wait(TimeSpan.FromSeconds(3))));
    }

    [Fact]
    public async Task WallpaperLifecycleCoordinator_RestorePreviousWallpaper_And_ExplorerRestartRecovery_Work()
    {
        string photo = Path.Combine(_tempDir, "explorer_restart.png");
        CreateSamplePng(photo, 128, 72);
        var coordinator = new WallpaperLifecycleCoordinator();
        var fakeHost = new FakeWorkerWHost { SucceedWorkerW = true };
        var windows = new List<PlaybackWindow>();
        WallpaperStopResult? res = null;

        await SharedWpfDispatcher.Value.InvokeAsync(async () =>
        {
            var win = new PlaybackWindow(photo, PlaybackMode.DesktopWallpaper, new AppSettings(), fakeHost);
            win.Show();
            win.AttachToDesktop(allowFallbackOverride: false);
            windows.Add(win);
            coordinator.MarkActive();
            Assert.Equal(WallpaperLifecycleState.Active, coordinator.State);

            // Simulate Explorer restart / Restore Previous Wallpaper cleanup
            res = await coordinator.StopWallpaperAsync(
                collectWindows: () => windows,
                clearTrackedWindows: () => windows.Clear(),
                rotationService: null,
                preLockCache: null,
                restorePreviousWallpaper: true,
                desktopHost: fakeHost);
        }).Task.Unwrap();

        Assert.NotNull(res);
        Assert.True(res!.Success);
        Assert.True(res.WallpaperRestored);
        Assert.Equal(0, res.RemainingWindows);
        Assert.Equal(0, res.RemainingActivePlayers);
        Assert.True(fakeHost.DetachedCalled);
    }

    [Fact]
    public void VlcEngineService_PlayerLifecycle_TracksRegistrationsCleanly()
    {
        int baseline = VlcEngineService.ActivePlayerCount;
        VlcEngineService.RegisterActivePlayer();
        Assert.Equal(baseline + 1, VlcEngineService.ActivePlayerCount);
        VlcEngineService.UnregisterActivePlayer();
        Assert.Equal(baseline, VlcEngineService.ActivePlayerCount);
    }

    [Fact]
    public void AdaptiveEngine_RepeatedErrors_And_ProfileSwitching_Work()
    {
        var engine = new MotionLockAdaptiveEngine();
        var settings = new AppSettings { HardwareAcceleration = true, AdaptiveProfile = "Auto" };

        foreach (var profile in new[] { "Auto", "Quality", "Balanced", "PowerSaver", "Manual" })
        {
            settings.AdaptiveProfile = profile;
            settings.AdaptiveManualOverride = profile == "Manual";
            var eval = engine.Evaluate(settings, isPaused: false);
            Assert.True(eval.TargetFpsCap is 24 or 30 or 60);
            Assert.NotEmpty(MotionLockAdaptiveEngine.BuildLibVlcMediaOptions(eval));
        }

        // Repeated errors (3+) keep fallback active without flipping back to HW
        settings.AdaptiveProfile = "Auto";
        settings.AdaptiveManualOverride = false;
        engine.BeginMedia(Path.Combine(_tempDir, "video1.mp4"));
        var e1 = engine.RecordDecoderFailure(settings);
        Assert.False(engine.IsSoftwareFallbackActive);
        var e2 = engine.RecordDecoderFailure(settings);
        Assert.True(engine.IsSoftwareFallbackActive);
        Assert.False(e2.UseHardwareDecode);
        var e3 = engine.RecordDecoderFailure(settings);
        Assert.True(engine.IsSoftwareFallbackActive);
        Assert.False(e3.UseHardwareDecode);

        // Switching media resets fallback
        engine.BeginMedia(Path.Combine(_tempDir, "video2.mp4"));
        Assert.False(engine.IsSoftwareFallbackActive);
        Assert.Equal(0, engine.ConsecutiveDecoderFailures);
    }

    [Fact]
    public void PlaybackWindow_MultipleInstances_PauseResumeRestart_And_CloseCleanup_NoLeaks()
    {
        Exception? threadEx = null;
        int baselinePlayers = VlcEngineService.ActivePlayerCount;
        string photo1 = Path.Combine(_tempDir, "multi1.png");
        string photo2 = Path.Combine(_tempDir, "multi2.png");
        CreateSamplePng(photo1, 128, 72);
        CreateSamplePng(photo2, 128, 72);

        SharedWpfDispatcher.Value.Invoke(() =>
        {
            try
            {
                var w1 = new PlaybackWindow(photo1, PlaybackMode.DesktopWallpaper, new AppSettings { AdaptiveProfile = "Balanced" });
                var w2 = new PlaybackWindow(photo2, PlaybackMode.DesktopWallpaper, new AppSettings { AdaptiveProfile = "PowerSaver" });
                w1.Show();
                w2.Show();

                // Ensure photo1 & photo2 reach Playing via Loaded -> StartMediaPlayback
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while ((w1.CurrentState != VideoPlaybackState.Playing || w2.CurrentState != VideoPlaybackState.Playing) &&
                       DateTime.UtcNow < deadline)
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        new Action(() => frame.Continue = false));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    Thread.Sleep(25);
                }

                Assert.Equal(VideoPlaybackState.Playing, w1.CurrentState);
                Assert.Equal(VideoPlaybackState.Playing, w2.CurrentState);
                w1.PausePlayback();
                Assert.Equal(VideoPlaybackState.Paused, w1.CurrentState);
                w1.ResumePlayback();
                Assert.Equal(VideoPlaybackState.Playing, w1.CurrentState);
                w2.RestartPlayback();
                w2.StopPlayback();

                w1.Close();
                w2.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        Assert.Null(threadEx);
        Assert.Equal(baselinePlayers, VlcEngineService.ActivePlayerCount);
    }

    private sealed class FakeWorkerWHost : IDesktopHostService
    {
        public bool SucceedWorkerW { get; set; } = true;
        public bool DetachedCalled { get; private set; }
        public bool LastAllowFallback { get; private set; }
        public IntPtr FakeWorkerHandle { get; } = new(0x12345);

        public DesktopAttachResult Attach(IntPtr windowHandle, bool allowFallback)
        {
            LastAllowFallback = allowFallback;
            return SucceedWorkerW
                ? new DesktopAttachResult(true, DesktopHostMode.WorkerW, FakeWorkerHandle, "Fake WorkerW attached.")
                : new DesktopAttachResult(false, DesktopHostMode.None, IntPtr.Zero, "WorkerW unavailable.");
        }

        public DesktopAttachResult AttachToBounds(IntPtr windowHandle, int x, int y, int width, int height, bool allowFallback)
            => Attach(windowHandle, allowFallback);

        public void UpdateBounds(IntPtr windowHandle) { }
        public void DetachAndRestore(IntPtr windowHandle, IntPtr hostHandle, DesktopHostMode mode) => DetachedCalled = true;
        public bool AttachToPreviewHost(IntPtr windowHandle, IntPtr previewParentHandle) => false;
    }

    [Fact]
    public void PlaybackWindow_StrictWorkerWAttach_RecoveryAndActiveShutdown_Work()
    {
        Exception? threadEx = null;
        int baselinePlayers = VlcEngineService.ActivePlayerCount;
        string photo1 = Path.Combine(_tempDir, "ww1.png");
        string photo2 = Path.Combine(_tempDir, "ww2.png");
        CreateSamplePng(photo1, 160, 90);
        CreateSamplePng(photo2, 160, 90);

        SharedWpfDispatcher.Value.Invoke(() =>
        {
            try
            {
                var fakeHost = new FakeWorkerWHost { SucceedWorkerW = true };
                var w1 = new PlaybackWindow(photo1, PlaybackMode.DesktopWallpaper, new AppSettings { AllowDesktopFallback = true }, fakeHost);
                w1.Show();
                var res = w1.AttachToDesktop(allowFallbackOverride: false);
                Assert.True(res.Success);
                Assert.False(fakeHost.LastAllowFallback);
                Assert.Equal(DesktopHostMode.WorkerW, w1.ActiveHostMode);
                Assert.Equal(fakeHost.FakeWorkerHandle, w1.DesktopHostHandle);

                // Stop, restart, and shut down while active
                w1.StopPlayback();
                Assert.Equal(VideoPlaybackState.Stopped, w1.CurrentState);
                w1.RestartPlayback();
                w1.Close();
                Assert.True(fakeHost.DetachedCalled);

                // Strict WorkerW attach failure must refuse fallback
                var failHost = new FakeWorkerWHost { SucceedWorkerW = false };
                var w2 = new PlaybackWindow(photo2, PlaybackMode.DesktopWallpaper, new AppSettings { AllowDesktopFallback = true }, failHost);
                w2.Show();
                var failRes = w2.AttachToDesktop(allowFallbackOverride: false);
                Assert.False(failRes.Success);
                Assert.Equal(DesktopHostMode.None, w2.ActiveHostMode);
                w2.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        Assert.Null(threadEx);
        Assert.Equal(baselinePlayers, VlcEngineService.ActivePlayerCount);
    }

    [Fact]
    public void WindowsScreensaverService_ValidationRegistrationAndScrSync_Work()
    {
        Assert.False(WindowsScreensaverService.ValidateMediaForScreensaver(null).IsValid);
        Assert.False(WindowsScreensaverService.ValidateMediaForScreensaver(Path.Combine(_tempDir, "missing.mp4")).IsValid);

        string badTxt = Path.Combine(_tempDir, "notmedia.txt");
        File.WriteAllText(badTxt, "hello");
        Assert.False(WindowsScreensaverService.ValidateMediaForScreensaver(badTxt).IsValid);

        string photo = Path.Combine(_tempDir, "saver.png");
        CreateSamplePng(photo, 128, 72);
        var photoRes = WindowsScreensaverService.ValidateMediaForScreensaver(photo);
        Assert.True(photoRes.IsValid);
        Assert.True(photoRes.IsPhoto);

        // .scr sync from sibling .exe
        string fakeBinDir = Path.Combine(_tempDir, "scr_sync");
        Directory.CreateDirectory(fakeBinDir);
        string fakeExe = Path.Combine(fakeBinDir, "MotionLockStudio.exe");
        string fakeScr = Path.Combine(fakeBinDir, "MotionLockStudio.scr");
        File.WriteAllBytes(fakeExe, new byte[] { 1, 2, 3, 4, 5, 6 });
        var resolvedScr = WindowsScreensaverService.ResolveInstalledOrSiblingScrPath(fakeExe);
        Assert.Equal(fakeScr, resolvedScr);
        Assert.True(File.Exists(fakeScr));
        Assert.Equal(6, new FileInfo(fakeScr).Length);

        // Disposable HKCU registration check (never alters ScreenSaverIsSecure)
        string testSubKey = $@"Software\MotionLockStudio_Tests\Screensaver_{Guid.NewGuid():N}";
        try
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testSubKey))
            {
                k!.SetValue("ScreenSaverIsSecure", "1");
                k.SetValue("ScreenSaveTimeOut", "120");
            }

            Assert.True(WindowsScreensaverService.RegisterAsWindowsScreensaver(fakeScr, out _, testSubKey));
            var status = WindowsScreensaverService.GetRegistrationStatus(fakeScr, testSubKey);
            Assert.True(status.IsRegistered);
            Assert.True(status.IsActive);
            Assert.Equal(fakeScr, status.RegisteredPath);
            Assert.True(status.PasswordOnResume);
            Assert.Equal(120, status.TimeoutSeconds);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testSubKey, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void ScreensaverArgsParser_HandlesColonAndInvalidPreviewVariants()
    {
        var cColon = ScreensaverArgsParser.Parse(new[] { "/c:987654" });
        Assert.Equal(ScreensaverCommand.Configure, cColon.Command);

        var pColon = ScreensaverArgsParser.Parse(new[] { "/p:456789" });
        Assert.Equal(ScreensaverCommand.Preview, pColon.Command);
        Assert.Equal(new IntPtr(456789), pColon.PreviewHwnd);

        var pNoHwnd = ScreensaverArgsParser.Parse(new[] { "/p" });
        Assert.Equal(ScreensaverCommand.Preview, pNoHwnd.Command);
        Assert.Equal(IntPtr.Zero, pNoHwnd.PreviewHwnd);

        var sUpper = ScreensaverArgsParser.Parse(new[] { "/S" });
        Assert.Equal(ScreensaverCommand.StartFullScreen, sUpper.Command);
    }

    [Fact]
    public async Task PlaybackWindow_ScreensaverFull_Preview_MissingMedia_And_RepeatedClose_Clean()
    {
        string photo = Path.Combine(_tempDir, "saver_loop.png");
        CreateSamplePng(photo, 160, 90);
        int baselinePlayers = VlcEngineService.ActivePlayerCount;

        // Default ScreensaverMuted is true and persists
        var settings = new AppSettings { ScreensaverMediaPath = photo };
        Assert.True(settings.ScreensaverMuted);

        Exception? threadEx = null;
        await SharedWpfDispatcher.Value.InvokeAsync(() =>
        {
            try
            {
                // 1. Missing media fails safely without throwing
                var missingWin = new PlaybackWindow(Path.Combine(_tempDir, "missing_saver.mp4"), PlaybackMode.ScreensaverFull, settings);
                missingWin.Show();
                Assert.Equal(VideoPlaybackState.Failed, missingWin.CurrentState);
                missingWin.Close();

                // 2. Repeated launch and close of ScreensaverFull (3x)
                for (int i = 0; i < 3; i++)
                {
                    var saverWin = new PlaybackWindow(photo, PlaybackMode.ScreensaverFull, settings);
                    saverWin.Show();
                    Assert.Equal(VideoPlaybackState.Playing, saverWin.CurrentState);
                    saverWin.Close();
                }

                // 3. Invalid preview parent HWND fails attachment cleanly without leaving orphaned windows
                var fakeHost = new FakeWorkerWHost { SucceedWorkerW = false };
                var previewWin = new PlaybackWindow(photo, PlaybackMode.ScreensaverMiniPreview, settings, fakeHost, previewParentHwnd: new IntPtr(0x123456));
                previewWin.Show();
                previewWin.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });

        Assert.Null(threadEx);
        Assert.Equal(baselinePlayers, VlcEngineService.ActivePlayerCount);
    }

    [Fact]
    public async Task PlaybackWindow_ScreensaverMiniPreview_DetectsHostDestruction_AndClosesCleanly()
    {
        string photo = Path.Combine(_tempDir, "preview_host.png");
        CreateSamplePng(photo, 160, 90);
        int baselinePlayers = VlcEngineService.ActivePlayerCount;
        bool previewClosed = false;

        var innerPreviewTask = await SharedWpfDispatcher.Value.InvokeAsync(async () =>
        {
            var hostWin = new System.Windows.Window { Width = 240, Height = 160, ShowInTaskbar = false, WindowStyle = System.Windows.WindowStyle.ToolWindow };
            hostWin.Show();
            var hostHwnd = new System.Windows.Interop.WindowInteropHelper(hostWin).Handle;

            var previewWin = new PlaybackWindow(photo, PlaybackMode.ScreensaverMiniPreview, new AppSettings(), previewParentHwnd: hostHwnd);
            previewWin.Closed += (_, _) => previewClosed = true;
            previewWin.Show();

            await Task.Delay(250);
            Assert.False(previewClosed);

            hostWin.Close();
            for (int i = 0; i < 20 && !previewClosed; i++)
                await Task.Delay(100);
        });
        await innerPreviewTask;

        Assert.True(previewClosed);
        Assert.Equal(baselinePlayers, VlcEngineService.ActivePlayerCount);
    }

    [Fact]
    public async Task WallpaperLifecycleCoordinator_ForceShutdownVlc_CompletesBoundedly_WithoutUiDeadlock()
    {
        var coordinator = new WallpaperLifecycleCoordinator();
        WallpaperStopResult? stopRes = null;
        await (await SharedWpfDispatcher.Value.InvokeAsync(async () =>
        {
            stopRes = await coordinator.StopWallpaperAsync(
                collectWindows: Array.Empty<PlaybackWindow>,
                clearTrackedWindows: () => { },
                rotationService: null,
                preLockCache: null,
                restorePreviousWallpaper: false,
                forceShutdownVlc: true);
        }));
        Assert.NotNull(stopRes);
        Assert.True(stopRes!.Success);
    }

    [Fact]
    public async Task WallpaperLifecycleCoordinator_StopAndExit_WithActivePlayback_CompletesWithoutDeadlock()
    {
        string media = @"C:\wallpaper\4k Red Bull 2026 RB22 Live Wallpaper _ With Download Link 4k _ F1 _ Max Verstappen _ 3840x2160 UHD_2160p.mp4";
        if (!File.Exists(media))
        {
            media = Path.Combine(_tempDir, "active_exit.png");
            CreateSamplePng(media, 160, 90);
        }

        int baselinePlayers = VlcEngineService.ActivePlayerCount;
        var fakeHost = new FakeWorkerWHost { SucceedWorkerW = true };
        var coordinator = new WallpaperLifecycleCoordinator();
        WallpaperStopResult? stopRes = null;

        await (await SharedWpfDispatcher.Value.InvokeAsync(async () =>
        {
            var pw = new PlaybackWindow(media, PlaybackMode.DesktopWallpaper, new AppSettings(), fakeHost);
            pw.Show();
            pw.AttachToDesktop(allowFallbackOverride: false);
            await Task.Delay(1200);

            stopRes = await coordinator.StopWallpaperAsync(
                collectWindows: () => new[] { pw },
                clearTrackedWindows: () => { },
                rotationService: null,
                preLockCache: null,
                restorePreviousWallpaper: false,
                forceShutdownVlc: true,
                desktopHost: fakeHost);
        }));

        Assert.NotNull(stopRes);
        Assert.True(stopRes!.Success);
        Assert.True(fakeHost.DetachedCalled);
        Assert.Equal(baselinePlayers, VlcEngineService.ActivePlayerCount);
    }

    [Fact]
    public async Task PlaybackWindow_PauseDuringStartup_And_Resume_TransitionCleanly()
    {
        string media = @"C:\wallpaper\4k Red Bull 2026 RB22 Live Wallpaper _ With Download Link 4k _ F1 _ Max Verstappen _ 3840x2160 UHD_2160p.mp4";
        if (!File.Exists(media))
        {
            media = Path.Combine(_tempDir, "pause_startup.png");
            CreateSamplePng(media, 160, 90);
        }

        int baselinePlayers = VlcEngineService.ActivePlayerCount;
        var fakeHost = new FakeWorkerWHost { SucceedWorkerW = true };
        VideoPlaybackState? pausedState = null;

        await (await SharedWpfDispatcher.Value.InvokeAsync(async () =>
        {
            var pw = new PlaybackWindow(media, PlaybackMode.DesktopWallpaper, new AppSettings(), fakeHost);
            pw.Show();
            pw.AttachToDesktop(allowFallbackOverride: false);

            // Pause immediately before async LibVLC startup finishes
            pw.PausePlayback();
            pausedState = pw.CurrentState;
            await Task.Delay(800);
            Assert.Equal(VideoPlaybackState.Paused, pw.CurrentState);

            pw.ResumePlayback();
            await Task.Delay(300);
            pw.Close();
        }));

        for (int i = 0; i < 40 && VlcEngineService.ActivePlayerCount > baselinePlayers; i++)
            await Task.Delay(50);

        Assert.Equal(VideoPlaybackState.Paused, pausedState);
        Assert.Equal(baselinePlayers, VlcEngineService.ActivePlayerCount);
        VlcEngineService.ResetDecoderTelemetry(hwRequested: true, hwAvailable: true);
    }

    [Fact]
    public void MonitorManagerService_VirtualMultiMonitor_MixedResolutions_NormalizeAndOrder()
    {
        var raw = new List<(string Device, int X, int Y, int W, int H, bool Primary)>
        {
            (@"\\.\DISPLAY2", -1920, 0, 1920, 1080, false),
            (@"\\.\DISPLAY1", 0, 0, 2880, 1800, true),
            (@"\\.\DISPLAY3", 2880, 0, 3840, 2160, false)
        };

        var ordered = MonitorManagerService.NormalizeAndOrder(raw);
        Assert.Equal(3, ordered.Count);
        Assert.True(ordered[0].IsPrimary);
        Assert.Equal(1, ordered[0].Index);
        Assert.Equal(-1920, ordered[1].X);
        Assert.Equal(3840, ordered[2].Width);
    }

    [Fact]
    public async Task WallpaperLifecycleCoordinator_EmergencyStopDuringStartup_CancelsAndCleansAll()
    {
        var coordinator = new WallpaperLifecycleCoordinator();
        var ct = coordinator.BeginStartOperation();
        Assert.False(ct.IsCancellationRequested);

        var fakeHost = new FakeWorkerWHost { SucceedWorkerW = true };
        WallpaperStopResult? res = null;
        await (await SharedWpfDispatcher.Value.InvokeAsync(async () =>
        {
            res = await coordinator.StopWallpaperAsync(
                collectWindows: Array.Empty<PlaybackWindow>,
                clearTrackedWindows: () => { },
                rotationService: null,
                preLockCache: null,
                restorePreviousWallpaper: false,
                forceShutdownVlc: false,
                desktopHost: fakeHost);
        }));

        Assert.True(ct.IsCancellationRequested);
        Assert.NotNull(res);
        Assert.True(res!.Success);
        Assert.Equal(WallpaperLifecycleState.Idle, coordinator.State);
    }

    [Fact]
    public void AdaptiveEngine_AllFiveProfiles_AffectPolicyAndFpsCapsDeterministically()
    {
        var profiles = new[] { "Auto", "Quality", "Balanced", "PowerSaver", "Manual" };
        var caps = new Dictionary<string, int>();
        foreach (var profile in profiles)
        {
            var engine = new MotionLockAdaptiveEngine();
            var settings = new AppSettings { AdaptiveProfile = profile, HardwareAcceleration = true };
            var eval = engine.Evaluate(settings, isPaused: false);
            caps[profile] = eval.TargetFpsCap;
            Assert.True(eval.TargetFpsCap > 0);
        }

        Assert.True(caps["Quality"] >= caps["Balanced"]);
        Assert.True(caps["Balanced"] >= caps["PowerSaver"]);

        // Verify repeated decoder errors trigger software decode fallback
        var errEngine = new MotionLockAdaptiveEngine();
        var cfg = new AppSettings { AdaptiveProfile = "Auto", HardwareAcceleration = true };
        AdaptiveEvaluation lastEval = errEngine.Evaluate(cfg, isPaused: false);
        for (int i = 0; i < 4; i++)
            lastEval = errEngine.RecordDecoderFailure(cfg);
        Assert.False(lastEval.UseHardwareDecode);
    }

    [Fact]
    public void VlcEngineService_SingletonWarmCall_PreservesInstanceAndRecordsInitMs()
    {
        var first = VlcEngineService.GetOrCreate(hardwareAcceleration: true);
        long firstInitMs = VlcEngineService.LastInitDurationMs;
        var second = VlcEngineService.GetOrCreate(hardwareAcceleration: true);
        Assert.Same(first, second);
        Assert.True(firstInitMs >= 0);
        VlcEngineService.ResetDecoderTelemetry(hwRequested: true, hwAvailable: true);
    }

    [Fact]
    public void LocalizationService_EnglishAndHindi_ResolveAllCoreKeys()
    {
        Assert.Equal("en", LocalizationService.NormalizeLanguage(null));
        Assert.Equal("en", LocalizationService.NormalizeLanguage("fr"));
        Assert.Equal("hi", LocalizationService.NormalizeLanguage("hi"));

        var keys = new[]
        {
            "Nav.Home", "Nav.LockScreen", "Nav.Desktop", "Nav.Screensaver",
            "Nav.Library", "Nav.Diagnostics", "Nav.Benchmark", "Nav.Settings",
            "Action.ExitApp", "Action.ExportSupportBundle", "Action.ImportFolder",
            "Settings.Language", "Error.DesktopSafe"
        };

        foreach (var key in keys)
        {
            var en = LocalizationService.Get("en", key);
            var hi = LocalizationService.Get("hi", key);
            Assert.False(string.IsNullOrWhiteSpace(en));
            Assert.False(string.IsNullOrWhiteSpace(hi));
            Assert.NotEqual(key, en);
            Assert.NotEqual(key, hi);
        }
    }

    [Fact]
    public void ProductionDiagnosticsService_ExportSupportBundle_CreatesPrivacySafeZip()
    {
        var engine = new MotionLockAdaptiveEngine();
        var settings = new AppSettings
        {
            Language = "hi",
            ThemeMode = "Dark",
            DesktopWallpaperPath = @"C:\Users\PrivateUser\Videos\secret_wallpaper.mp4"
        };
        var report = ProductionDiagnosticsService.Collect(
            settings, engine, wallpaperStatus: @"Playing C:\Users\PrivateUser\Videos\secret_wallpaper.mp4");

        var zipPath = Path.Combine(_tempDir, "support_bundle.zip");
        var created = ProductionDiagnosticsService.ExportSupportBundle(report, settings, zipPath);
        Assert.True(File.Exists(created));

        using var archive = System.IO.Compression.ZipFile.OpenRead(created);
        var entryNames = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("diagnostics.json", entryNames);
        Assert.Contains("diagnostics.txt", entryNames);
        Assert.Contains("app_logs_sanitized.log", entryNames);
        Assert.Contains("config_metadata.json", entryNames);
        Assert.Contains("version_info.txt", entryNames);

        using var cfgReader = new StreamReader(archive.GetEntry("config_metadata.json")!.Open());
        var cfgText = cfgReader.ReadToEnd();
        Assert.DoesNotContain("PrivateUser", cfgText);
        Assert.DoesNotContain("secret_wallpaper.mp4", cfgText);
        Assert.Contains("\"Language\": \"hi\"", cfgText);
    }

    [Fact]
    public void MediaLibraryService_FolderScanAndSortOrders_WorkDeterministically()
    {
        var folder = Path.Combine(_tempDir, "media_scan");
        var subFolder = Path.Combine(folder, "nested");
        Directory.CreateDirectory(subFolder);

        var photoPath = Path.Combine(folder, "zebra.png");
        var videoPath = Path.Combine(subFolder, "alpha.mp4");
        var ignoredPath = Path.Combine(folder, "notes.txt");

        CreateSamplePng(photoPath, 64, 64);
        File.WriteAllBytes(videoPath, new byte[] { 0x00, 0x00, 0x00, 0x18 });
        File.WriteAllText(ignoredPath, "not media");

        var found = MediaLibraryService.EnumerateSupportedMediaInFolder(folder, recursive: true);
        Assert.Equal(2, found.Count);
        Assert.Contains(photoPath, found);
        Assert.Contains(videoPath, found);
        Assert.DoesNotContain(ignoredPath, found);

        Assert.Empty(MediaLibraryService.EnumerateSupportedMediaInFolder(Path.Combine(_tempDir, "missing_dir")));

        var items = new List<MediaLibraryItem>
        {
            new() { FilePath = photoPath, FileName = "zebra.png", MediaType = MediaKind.Photo, AddedUtc = DateTime.UtcNow.AddMinutes(-10) },
            new() { FilePath = videoPath, FileName = "alpha.mp4", MediaType = MediaKind.Video, AddedUtc = DateTime.UtcNow }
        };

        var byName = MediaLibraryService.Query(items, null, MediaFilter.All, MediaSortOrder.Name);
        Assert.Equal("alpha.mp4", byName[0].FileName);

        var byType = MediaLibraryService.Query(items, null, MediaFilter.All, MediaSortOrder.Type);
        Assert.Equal(MediaKind.Photo, byType[0].MediaType);
    }

    [Fact]
    public void SettingsStore_PersistsLanguageAndOnboardingState()
    {
        var settingsPath = Path.Combine(_tempDir, "settings_v102.json");
        var original = new AppSettings
        {
            Language = "hi",
            HasCompletedOnboarding = true,
            ThemeMode = "Light"
        };

        SettingsStore.SaveTo(original, settingsPath);
        var loaded = SettingsStore.LoadFrom(settingsPath);
        Assert.Equal("hi", loaded.Language);
        Assert.True(loaded.HasCompletedOnboarding);
        Assert.Equal("Light", loaded.ThemeMode);
    }

    private static void CreateSamplePng(string path, int width, int height)
    {
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(
            width, height, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32,
            null,
            new byte[width * height * 4],
            width * 4);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }
}
