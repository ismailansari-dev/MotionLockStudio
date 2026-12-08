using System.Diagnostics;
using System.IO;
using MotionLockStudio.Services.Experimental;

namespace MotionLockStudio.Services;

public sealed record CachedLockFrame(
    long GenerationId,
    string SourceVideoPath,
    long PlaybackPositionMs,
    int Width,
    int Height,
    string ImagePath,
    DateTimeOffset CapturedUtc);

public sealed record PreLockCacheMetrics(
    long CurrentGeneration,
    int DecoderInitCount,
    int RefreshCount,
    int StaleDiscardCount,
    int ErrorCount,
    long LastRefreshDurationMs,
    long LastFrameAgeMs,
    string? LatestImagePath);

/// <summary>
/// Continuously maintains a bounded, generation-guarded pre-lock JPEG frame cache
/// using a single reused Media Foundation decoder + LockScreenFrameRingBuffer so
/// SessionLock handoff requires zero decoder initialization.
/// </summary>
public sealed class PreLockFrameCacheService : IDisposable
{
    public static string CacheDirectory { get; } = Path.Combine(
        LockScreenFrameService.LockScreenFolder,
        "prelock_cache");

    private readonly object _sync = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly string _cacheDir;
    private readonly Func<string, long, string, CancellationToken, Task<(bool Ok, int Width, int Height)>>? _customExtractor;

    private NativeMediaFoundationFrameSource? _reusedSource;
    private LockScreenFrameRingBuffer? _reusedRing;
    private string? _openVideoPath;

    private CachedLockFrame? _latestFrame;
    private long _generation = 1;
    private int _decoderInitCount;
    private int _refreshCount;
    private int _staleDiscardCount;
    private int _errorCount;
    private long _lastRefreshDurationMs;
    private bool _disposed;
    private CancellationTokenSource? _activeRefreshCts;

    public PreLockFrameCacheService(
        string? cacheDirectory = null,
        Func<string, long, string, CancellationToken, Task<(bool Ok, int Width, int Height)>>? customExtractor = null)
    {
        _cacheDir = cacheDirectory ?? CacheDirectory;
        _customExtractor = customExtractor;
    }

    public long CurrentGeneration => Interlocked.Read(ref _generation);

    public PreLockCacheMetrics GetMetrics()
    {
        lock (_sync)
        {
            long ageMs = _latestFrame is not null
                ? Math.Max(0, (long)(DateTimeOffset.UtcNow - _latestFrame.CapturedUtc).TotalMilliseconds)
                : -1;
            return new PreLockCacheMetrics(
                Interlocked.Read(ref _generation),
                _decoderInitCount,
                _refreshCount,
                _staleDiscardCount,
                _errorCount,
                _lastRefreshDurationMs,
                ageMs,
                _latestFrame?.ImagePath);
        }
    }

    public void NotifyMediaChanged(string? newVideoPath)
    {
        Interlocked.Increment(ref _generation);
        CancellationTokenSource? oldCts;
        lock (_sync)
        {
            oldCts = _activeRefreshCts;
            _activeRefreshCts = null;
            if (!string.Equals(_openVideoPath, newVideoPath, StringComparison.OrdinalIgnoreCase))
            {
                CloseDecoderLocked();
                _latestFrame = null;
            }
        }
        try { oldCts?.Cancel(); } catch { }
    }

    public void NotifySeekOrRestart()
    {
        Interlocked.Increment(ref _generation);
    }

    public async Task<bool> RefreshAsync(string? videoPath, long positionMs, CancellationToken externalCt = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
            return false;

        long capturedGen = Interlocked.Read(ref _generation);
        CancellationTokenSource linkedCts;
        lock (_sync)
        {
            if (_disposed) return false;
            _activeRefreshCts?.Cancel();
            _activeRefreshCts?.Dispose();
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            _activeRefreshCts = linkedCts;
        }

        try
        {
            await _refreshGate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            Interlocked.Increment(ref _staleDiscardCount);
            return false;
        }
        var sw = Stopwatch.StartNew();
        string? tempOut = null;
        try
        {
            if (_disposed || linkedCts.IsCancellationRequested || capturedGen != Interlocked.Read(ref _generation))
            {
                Interlocked.Increment(ref _staleDiscardCount);
                return false;
            }

            Directory.CreateDirectory(_cacheDir);
            string finalOut = Path.Combine(_cacheDir, $"prelock_g{capturedGen}.jpg");
            tempOut = finalOut + $".{Guid.NewGuid():N}.tmp";

            int w = 0, h = 0;
            bool ok = false;

            if (_customExtractor is not null)
            {
                (ok, w, h) = await _customExtractor(videoPath, positionMs, tempOut, linkedCts.Token).ConfigureAwait(false);
            }
            else if (MediaLibraryService.IsPhotoFile(videoPath))
            {
                File.Copy(videoPath, tempOut, overwrite: true);
                var (dw, dh) = DisplayMetricsHelper.GetPrimaryScreenPixels();
                w = dw; h = dh;
                ok = File.Exists(tempOut) && new FileInfo(tempOut).Length > 0;
            }
            else
            {
                (ok, w, h) = await ExtractWithReusedDecoderAsync(videoPath, positionMs, tempOut, linkedCts.Token).ConfigureAwait(false);
            }

            // Never let an older async capture overwrite a newer generation.
            if (!ok || _disposed || linkedCts.IsCancellationRequested || capturedGen != Interlocked.Read(ref _generation))
            {
                TryDeleteFile(tempOut);
                if (capturedGen != Interlocked.Read(ref _generation))
                    Interlocked.Increment(ref _staleDiscardCount);
                return false;
            }

            if (!File.Exists(tempOut) || new FileInfo(tempOut).Length == 0)
            {
                TryDeleteFile(tempOut);
                return false;
            }

            File.Move(tempOut, finalOut, overwrite: true);
            tempOut = null;

            var cached = new CachedLockFrame(
                capturedGen,
                videoPath,
                positionMs,
                w,
                h,
                finalOut,
                DateTimeOffset.UtcNow);

            lock (_sync)
            {
                if (capturedGen != Interlocked.Read(ref _generation))
                {
                    _staleDiscardCount++;
                    TryDeleteFile(finalOut);
                    return false;
                }
                _latestFrame = cached;
                _refreshCount++;
            }

            CleanupObsoleteFiles(keepPath: finalOut);
            return true;
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempOut);
            Interlocked.Increment(ref _staleDiscardCount);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(tempOut);
            Interlocked.Increment(ref _errorCount);
            AppLogger.Warn("PreLockCache", $"Disk/IO error during pre-lock frame refresh: {ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempOut);
            Interlocked.Increment(ref _errorCount);
            AppLogger.Warn("PreLockCache", $"Pre-lock frame refresh error: {ex.Message}");
            return false;
        }
        finally
        {
            sw.Stop();
            Interlocked.Exchange(ref _lastRefreshDurationMs, sw.ElapsedMilliseconds);
            try { _refreshGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private Task<(bool Ok, int Width, int Height)> ExtractWithReusedDecoderAsync(
        string videoPath, long positionMs, string tempJpgPath, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (_disposed) return (false, 0, 0);
                if (_reusedSource is null || !string.Equals(_openVideoPath, videoPath, StringComparison.OrdinalIgnoreCase))
                {
                    CloseDecoderLocked();
                    var src = new NativeMediaFoundationFrameSource();
                    if (!src.Open(videoPath, LockScreenRenderProfile.Profile1080p, hardwareDecode: true, out _))
                    {
                        src.Dispose();
                        return (false, 0, 0);
                    }
                    _reusedSource = src;
                    _reusedRing = new LockScreenFrameRingBuffer(src.TargetWidth, src.TargetHeight);
                    _openVideoPath = videoPath;
                    _decoderInitCount++;
                }

                using var cancelReg = ct.Register(() => _reusedSource?.Cancel());
                if (_reusedSource.LastTimestampMs > positionMs + 500)
                {
                    _reusedSource.Rewind();
                }

                bool gotFrame = false;
                for (int i = 0; i < 60 && !ct.IsCancellationRequested; i++)
                {
                    var slot = _reusedRing!.AcquireWriteSlot();
                    if (!_reusedSource.TryReadNextFrame(slot, out bool eos) || eos)
                        break;
                    _reusedRing.CommitWriteSlot();
                    gotFrame = true;
                    if (_reusedSource.LastTimestampMs >= positionMs)
                        break;
                }

                if (!gotFrame || ct.IsCancellationRequested)
                    return (false, 0, 0);

                if (_reusedRing!.TryBeginReadLatest(out var span, out _))
                {
                    try
                    {
                        var pixels = span.ToArray();
                        var (dw, dh) = DisplayMetricsHelper.GetPrimaryScreenPixels();
                        LockScreenFrameService.CropAndSaveBgraFrame(
                            pixels, _reusedRing.Width, _reusedRing.Height, dw, dh, tempJpgPath);
                        return (File.Exists(tempJpgPath), _reusedRing.Width, _reusedRing.Height);
                    }
                    finally
                    {
                        _reusedRing.EndReadLatest();
                    }
                }
                return (false, 0, 0);
            }
        }, ct);
    }

    public bool TryGetBestFrame(
        string? expectedVideoPath,
        TimeSpan maxFreshness,
        out CachedLockFrame? frame,
        out bool isFallback,
        string? fallbackExportPath = null)
    {
        lock (_sync)
        {
            if (_latestFrame is not null && IsValidNonEmptyFile(_latestFrame.ImagePath))
            {
                bool matchesVideo = string.IsNullOrWhiteSpace(expectedVideoPath) ||
                                    string.Equals(_latestFrame.SourceVideoPath, expectedVideoPath, StringComparison.OrdinalIgnoreCase);
                bool fresh = (DateTimeOffset.UtcNow - _latestFrame.CapturedUtc) <= maxFreshness;

                if (matchesVideo && fresh)
                {
                    frame = _latestFrame;
                    isFallback = false;
                    return true;
                }

                // Stale or different video: still usable as last-known valid frame if no newer export exists
                frame = _latestFrame;
                isFallback = true;
                return true;
            }
        }

        string exportPath = fallbackExportPath ?? LockScreenFrameService.DefaultExportPath;
        if (IsValidNonEmptyFile(exportPath))
        {
            frame = new CachedLockFrame(
                0,
                expectedVideoPath ?? exportPath,
                0, 0, 0,
                exportPath,
                File.GetLastWriteTimeUtc(exportPath));
            isFallback = true;
            return true;
        }

        frame = null;
        isFallback = false;
        return false;
    }

    private static bool IsValidNonEmptyFile(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch { return false; }
    }

    private void CleanupObsoleteFiles(string keepPath)
    {
        try
        {
            if (!Directory.Exists(_cacheDir)) return;
            foreach (var file in Directory.EnumerateFiles(_cacheDir, "prelock_*"))
            {
                if (!string.Equals(file, keepPath, StringComparison.OrdinalIgnoreCase))
                    TryDeleteFile(file);
            }
        }
        catch { }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private void CloseDecoderLocked()
    {
        try { _reusedSource?.Cancel(); } catch { }
        try { _reusedSource?.Dispose(); } catch { }
        try { _reusedRing?.Dispose(); } catch { }
        _reusedSource = null;
        _reusedRing = null;
        _openVideoPath = null;
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            cts = _activeRefreshCts;
            _activeRefreshCts = null;
            CloseDecoderLocked();
        }
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
        _refreshGate.Dispose();
    }
}
