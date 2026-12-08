using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;
using MotionLockStudio.Models;

namespace MotionLockStudio.Services;

public sealed record ExtractedFrameInfo(
    int Index,
    TimeSpan Timestamp,
    string FormattedTime,
    string FilePath,
    int Width,
    int Height);

/// <summary>
/// Extracts high-quality Smart Fill cropped JPG frames from videos using LibVLC headless video callbacks.
/// </summary>
public static class LockScreenFrameService
{
    public static string LockScreenFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MotionLockStudio",
        "lockscreen");

    public static string FramesFolder { get; } = Path.Combine(LockScreenFolder, "frames");

    public static string DefaultExportPath { get; } = Path.Combine(LockScreenFolder, "MotionLock_LockScreen.jpg");

    public static async Task<TimeSpan> ProbeDurationAsync(string videoPath, CancellationToken ct = default)
    {
        var validation = VideoValidationService.Validate(videoPath);
        if (!validation.IsValid || validation.NormalizedPath is null)
            return TimeSpan.Zero;

        var libVlc = await Task.Run(() => VlcEngineService.GetOrCreate(hardwareAcceleration: true), ct);
        using var media = new Media(libVlc, new Uri(validation.NormalizedPath, UriKind.Absolute));
        await media.Parse(MediaParseOptions.ParseLocal, timeout: 4000, cancellationToken: ct);
        return media.Duration > 0 ? TimeSpan.FromMilliseconds(media.Duration) : TimeSpan.Zero;
    }

    public static async Task<IReadOnlyList<ExtractedFrameInfo>> ExtractTimelineFramesAsync(
        string videoPath,
        int frameCount,
        int targetDisplayWidth,
        int targetDisplayHeight,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        frameCount = Math.Clamp(frameCount, 1, 12);
        Directory.CreateDirectory(FramesFolder);

        var duration = await ProbeDurationAsync(videoPath, ct);
        if (duration <= TimeSpan.Zero)
            duration = TimeSpan.FromSeconds(10);

        var results = new List<ExtractedFrameInfo>(frameCount);
        for (int i = 0; i < frameCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            double fraction = frameCount == 1 ? 0.1 : 0.05 + (0.85 * i / (frameCount - 1));
            var ts = TimeSpan.FromMilliseconds(duration.TotalMilliseconds * fraction);
            var outPath = Path.Combine(FramesFolder, $"frame_{i:00}.jpg");

            var info = await ExtractFrameAsync(videoPath, ts, targetDisplayWidth, targetDisplayHeight, outPath, ct);
            results.Add(info with { Index = i });
            progress?.Report((int)Math.Round((i + 1) * 100.0 / frameCount));
        }

        return results;
    }

    public static async Task<ExtractedFrameInfo> ExtractFrameAsync(
        string videoPath,
        TimeSpan timestamp,
        int targetDisplayWidth,
        int targetDisplayHeight,
        string outputJpgPath,
        CancellationToken ct = default)
    {
        var validation = VideoValidationService.Validate(videoPath);
        if (!validation.IsValid || validation.NormalizedPath is null)
            throw new FileNotFoundException(validation.ErrorMessage, videoPath);

        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var libVlc = VlcEngineService.GetOrCreate(hardwareAcceleration: false);

            using var media = new Media(libVlc, new Uri(validation.NormalizedPath, UriKind.Absolute));
            media.AddOption(":no-audio");

            using var mp = new MediaPlayer(media);
            mp.Mute = true;

            byte[]? frameBuffer = null;
            GCHandle bufferHandle = default;
            int srcW = 0, srcH = 0, srcPitch = 0;
            bool seekIssued = timestamp <= TimeSpan.FromMilliseconds(150);
            int postSeekFrames = 0;
            using var frameReady = new ManualResetEventSlim(false);
            using var errorEvent = new ManualResetEventSlim(false);

            uint VideoFormatCallback(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
            {
                // Request RV32 (BGRA32)
                var rv32 = Encoding.ASCII.GetBytes("RV32");
                Marshal.Copy(rv32, 0, chroma, 4);

                srcW = (int)width;
                srcH = (int)height;
                srcPitch = srcW * 4;
                pitches = (uint)srcPitch;
                lines = height;

                frameBuffer = new byte[srcPitch * srcH];
                bufferHandle = GCHandle.Alloc(frameBuffer, GCHandleType.Pinned);
                return 1;
            }

            void VideoCleanupCallback(ref IntPtr opaque)
            {
                if (bufferHandle.IsAllocated)
                    bufferHandle.Free();
            }

            IntPtr LockCallback(IntPtr opaque, IntPtr planes)
            {
                if (bufferHandle.IsAllocated)
                    Marshal.WriteIntPtr(planes, bufferHandle.AddrOfPinnedObject());
                return IntPtr.Zero;
            }

            void UnlockCallback(IntPtr opaque, IntPtr picture, IntPtr planes) { }

            void DisplayCallback(IntPtr opaque, IntPtr picture)
            {
                if (!seekIssued)
                {
                    seekIssued = true;
                    mp.Time = (long)timestamp.TotalMilliseconds;
                    return;
                }

                postSeekFrames++;
                if (timestamp <= TimeSpan.FromMilliseconds(150) || postSeekFrames >= 2)
                {
                    frameReady.Set();
                }
            }

            mp.SetVideoFormatCallbacks(VideoFormatCallback, VideoCleanupCallback);
            mp.SetVideoCallbacks(LockCallback, UnlockCallback, DisplayCallback);
            mp.EncounteredError += (_, _) => errorEvent.Set();

            try
            {
                if (!mp.Play())
                    throw new InvalidOperationException("LibVLC could not start headless frame extraction.");

                var waitHandles = new[] { frameReady.WaitHandle, errorEvent.WaitHandle, ct.WaitHandle };
                int signaled = WaitHandle.WaitAny(waitHandles, TimeSpan.FromSeconds(10));

                if (signaled == 1)
                    throw new InvalidOperationException("LibVLC encountered an error while decoding the video frame.");
                if (signaled == 2)
                    ct.ThrowIfCancellationRequested();
                if (signaled == WaitHandle.WaitTimeout || frameBuffer is null || srcW <= 0 || srcH <= 0)
                    throw new TimeoutException("Timed out waiting for decoded video frame.");

                // Copy buffer before stopping player so CleanupCallback doesn't unpin while encoding.
                var snapshot = (byte[])frameBuffer.Clone();
                mp.Stop();

                var (outW, outH) = CropAndSaveBgraFrame(
                    snapshot, srcW, srcH, targetDisplayWidth, targetDisplayHeight, outputJpgPath);

                AppLogger.Info("LockScreenFrame",
                    $"Extracted frame at {timestamp:mm\\:ss\\.f} ({srcW}x{srcH} -> SmartFill {outW}x{outH}) to '{outputJpgPath}'.");

                return new ExtractedFrameInfo(
                    0,
                    timestamp,
                    timestamp.ToString(@"mm\:ss"),
                    outputJpgPath,
                    outW,
                    outH);
            }
            finally
            {
                try { mp.Stop(); } catch { }
            }
        }, ct);
    }

    /// <summary>
    /// Crops a BGRA32 frame using Smart Fill (preserving aspect ratio, symmetric center crop)
    /// and saves it as a high-quality JPG.
    /// </summary>
    public static (int Width, int Height) CropAndSaveBgraFrame(
        byte[] bgraPixels,
        int srcWidth,
        int srcHeight,
        int targetDisplayWidth,
        int targetDisplayHeight,
        string outputJpgPath)
    {
        if (srcWidth <= 0 || srcHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(srcWidth), "Source frame dimensions must be positive.");

        int stride = srcWidth * 4;
        var source = BitmapSource.Create(
            srcWidth,
            srcHeight,
            96, 96,
            PixelFormats.Bgra32,
            null,
            bgraPixels,
            stride);

        var layout = VideoScalingService.CalculateLayout(
            srcWidth,
            srcHeight,
            Math.Max(1, targetDisplayWidth),
            Math.Max(1, targetDisplayHeight),
            VideoScalingMode.SmartFill);

        BitmapSource cropped = source;
        if (layout.CropWidth > 0 && layout.CropHeight > 0 &&
            (layout.CropWidth != srcWidth || layout.CropHeight != srcHeight))
        {
            cropped = new CroppedBitmap(
                source,
                new Int32Rect(layout.CropLeft, layout.CropTop, layout.CropWidth, layout.CropHeight));
        }

        // Convert to Bgr32 for clean JPEG encoding (no alpha channel).
        var converted = new FormatConvertedBitmap(cropped, PixelFormats.Bgr32, null, 0);

        var dir = Path.GetDirectoryName(outputJpgPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = outputJpgPath + $".{Guid.NewGuid():N}.tmp";
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(converted));

        using (var fs = File.Create(tempPath))
        {
            encoder.Save(fs);
        }
        File.Move(tempPath, outputJpgPath, overwrite: true);

        return (converted.PixelWidth, converted.PixelHeight);
    }

    /// <summary>
    /// Extracts a single frame near <paramref name="positionMs"/> using the native Media Foundation decoder
    /// and a bounded <see cref="Experimental.LockScreenFrameRingBuffer"/>, saving an optimized Smart Fill JPEG.
    /// Falls back to LibVLC frame extraction only if Media Foundation cannot open the codec.
    /// </summary>
    public static async Task<bool> ExtractFrameWithMediaFoundationAsync(
        string videoPath,
        long positionMs,
        int targetDisplayWidth,
        int targetDisplayHeight,
        string outputJpgPath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
            return false;

        if (MediaLibraryService.IsPhotoFile(videoPath))
        {
            var dir = Path.GetDirectoryName(outputJpgPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(videoPath, outputJpgPath, overwrite: true);
            return File.Exists(outputJpgPath);
        }

        bool mfExtracted = await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var source = new Experimental.NativeMediaFoundationFrameSource();
            using var cancelReg = ct.Register(() => source.Cancel());
            if (!source.Open(videoPath, Experimental.LockScreenRenderProfile.Profile1080p, hardwareDecode: true, out _))
                return false;

            using var ring = new Experimental.LockScreenFrameRingBuffer(source.TargetWidth, source.TargetHeight);
            long targetTs = Math.Max(0, positionMs);
            int maxFramesToScan = targetTs > 0 ? 90 : 2;
            bool gotFrame = false;

            for (int i = 0; i < maxFramesToScan && !ct.IsCancellationRequested; i++)
            {
                var slot = ring.AcquireWriteSlot();
                if (!source.TryReadNextFrame(slot, out bool eos) || eos)
                    break;

                ring.CommitWriteSlot();
                gotFrame = true;

                if (source.LastTimestampMs >= targetTs)
                    break;
            }

            if (!gotFrame || ct.IsCancellationRequested)
                return false;

            if (ring.TryBeginReadLatest(out var frameSpan, out _))
            {
                try
                {
                    var pixels = frameSpan.ToArray();
                    CropAndSaveBgraFrame(
                        pixels,
                        ring.Width,
                        ring.Height,
                        targetDisplayWidth,
                        targetDisplayHeight,
                        outputJpgPath);
                    return File.Exists(outputJpgPath);
                }
                finally
                {
                    ring.EndReadLatest();
                }
            }

            return false;
        }, ct);

        if (mfExtracted || ct.IsCancellationRequested)
            return mfExtracted;

        try
        {
            var info = await ExtractFrameAsync(
                videoPath,
                TimeSpan.FromMilliseconds(Math.Max(0, positionMs)),
                targetDisplayWidth,
                targetDisplayHeight,
                outputJpgPath,
                ct);
            return File.Exists(info.FilePath);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ChimeraFrame", $"Fallback frame extraction failed: {ex.Message}");
            return false;
        }
    }
}
