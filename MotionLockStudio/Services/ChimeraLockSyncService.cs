using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using MotionLockStudio.Models;

namespace MotionLockStudio.Services;

public sealed record ChimeraSyncSnapshot(
    bool IsLocked,
    bool IsSuspended,
    int LockCount,
    int UnlockCount,
    int DuplicateLockIgnoredCount,
    int DuplicateUnlockIgnoredCount,
    int SleepCount,
    int ResumeCount,
    int CancelledHandoffCount,
    int FailedHandoffCount,
    int TimedOutHandoffCount,
    int FallbackHandoffCount,
    int PreservedExistingCount,
    long LastLockTransitionMs,
    long LastLockCallbackDurationMs,
    long LastImageApplyDurationMs,
    long LastFrameAgeAtLockMs,
    long LastUnlockTransitionMs,
    string LastHandoffResult);

/// <summary>
/// Safe Project Chimera lock/unlock &amp; sleep/resume coordinator running strictly in WinSta0\Default.
/// Suspends desktop decoding immediately on SessionLock/Suspend, applies the latest pre-cached frame
/// asynchronously via LockScreen.SetImageFileAsync (without initializing decoders on lock), preserves
/// existing Windows Lock Screen on missing/stale/corrupt cache, and resumes on SessionUnlock.
/// </summary>
public sealed class ChimeraLockSyncService : IDisposable
{
    private readonly object _sync = new();
    private readonly Action _pausePlayback;
    private readonly Action<long?> _resumePlayback;
    private readonly Func<(string? VideoPath, long PositionMs)> _getPlaybackState;
    private readonly PreLockFrameCacheService? _preLockCache;
    private readonly Func<string, CancellationToken, Task<LockScreenApplyResult>> _applyLockImageAsync;
    private readonly Func<bool> _isSyncEnabled;
    private readonly TimeSpan _applyTimeout;
    private readonly TimeSpan _maxCacheFreshness;
    private readonly string? _fallbackExportPath;

    private CancellationTokenSource? _activeLockCts;
    private bool _isLocked;
    private bool _isSuspended;
    private bool _disposed;
    private long _lastPositionMs;

    private int _lockCount;
    private int _unlockCount;
    private int _dupLockIgnored;
    private int _dupUnlockIgnored;
    private int _sleepCount;
    private int _resumeCount;
    private int _cancelledHandoffCount;
    private int _failedHandoffCount;
    private int _timedOutHandoffCount;
    private int _fallbackHandoffCount;
    private int _preservedExistingCount;
    private long _lastLockTransitionMs;
    private long _lastLockCallbackDurationMs;
    private long _lastImageApplyDurationMs;
    private long _lastFrameAgeAtLockMs = -1;
    private long _lastUnlockTransitionMs;
    private string _lastHandoffResult = "Idle";

    public ChimeraLockSyncService(
        Action pausePlayback,
        Action<long?> resumePlayback,
        Func<(string? VideoPath, long PositionMs)> getPlaybackState,
        PreLockFrameCacheService? preLockCache = null,
        Func<bool>? isSyncEnabled = null,
        Func<string, CancellationToken, Task<LockScreenApplyResult>>? applyLockImageAsync = null,
        TimeSpan? applyTimeout = null,
        TimeSpan? maxCacheFreshness = null,
        string? fallbackExportPath = null,
        bool subscribeSystemEvents = true)
    {
        _pausePlayback = pausePlayback;
        _resumePlayback = resumePlayback;
        _getPlaybackState = getPlaybackState;
        _preLockCache = preLockCache;
        _isSyncEnabled = isSyncEnabled ?? (() => true);
        _applyLockImageAsync = applyLockImageAsync ?? DefaultApplyLockImageAsync;
        _applyTimeout = applyTimeout ?? TimeSpan.FromMilliseconds(2500);
        _maxCacheFreshness = maxCacheFreshness ?? TimeSpan.FromSeconds(120);
        _fallbackExportPath = fallbackExportPath;

        if (subscribeSystemEvents)
        {
            SystemEvents.SessionSwitch += OnSystemSessionSwitch;
            SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
        }
    }

    public ChimeraSyncSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return new ChimeraSyncSnapshot(
                _isLocked,
                _isSuspended,
                _lockCount,
                _unlockCount,
                _dupLockIgnored,
                _dupUnlockIgnored,
                _sleepCount,
                _resumeCount,
                _cancelledHandoffCount,
                _failedHandoffCount,
                _timedOutHandoffCount,
                _fallbackHandoffCount,
                _preservedExistingCount,
                _lastLockTransitionMs,
                _lastLockCallbackDurationMs,
                _lastImageApplyDurationMs,
                _lastFrameAgeAtLockMs,
                _lastUnlockTransitionMs,
                _lastHandoffResult);
        }
    }

    private void OnSystemSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (_disposed) return;
        if (e.Reason == SessionSwitchReason.SessionLock)
            _ = HandleSessionLockAsync();
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
            _ = HandleSessionUnlockAsync();
    }

    private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.Mode == PowerModes.Suspend)
            HandlePowerSuspend();
        else if (e.Mode == PowerModes.Resume)
            HandlePowerResume();
    }

    public async Task HandleSessionLockAsync()
    {
        CancellationTokenSource cts;
        string? videoPath;
        long posMs;

        var swTotal = Stopwatch.StartNew();
        var swCallback = Stopwatch.StartNew();

        lock (_sync)
        {
            if (_disposed) return;
            if (_isLocked)
            {
                _dupLockIgnored++;
                return;
            }

            _isLocked = true;
            _lockCount++;
            _activeLockCts?.Cancel();
            _activeLockCts?.Dispose();
            cts = new CancellationTokenSource();
            _activeLockCts = cts;

            (videoPath, posMs) = _getPlaybackState();
            _lastPositionMs = posMs;
        }

        try
        {
            // Suspend desktop playback immediately so CPU/GPU consumption drops at once.
            _pausePlayback();

            if (!_isSyncEnabled())
            {
                swCallback.Stop();
                lock (_sync)
                {
                    _lastLockCallbackDurationMs = swCallback.ElapsedMilliseconds;
                    _lastHandoffResult = "Paused (Lock Screen sync disabled in settings)";
                }
                return;
            }

            CachedLockFrame? cachedFrame = null;
            bool isFallback = false;
            bool hasFrame = _preLockCache?.TryGetBestFrame(
                videoPath, _maxCacheFreshness, out cachedFrame, out isFallback, _fallbackExportPath) ?? false;

            swCallback.Stop();
            lock (_sync)
            {
                _lastLockCallbackDurationMs = swCallback.ElapsedMilliseconds;
            }

            if (!hasFrame || cachedFrame is null)
            {
                lock (_sync)
                {
                    _preservedExistingCount++;
                    _lastFrameAgeAtLockMs = -1;
                    _lastImageApplyDurationMs = 0;
                    _lastHandoffResult = "No valid cached frame; existing Windows Lock Screen preserved.";
                }
                AppLogger.Info("ChimeraSync", "SessionLock: no valid cached frame; existing Windows Lock Screen preserved.");
                return;
            }

            long ageMs = Math.Max(0, (long)(DateTimeOffset.UtcNow - cachedFrame.CapturedUtc).TotalMilliseconds);
            lock (_sync)
            {
                _lastFrameAgeAtLockMs = ageMs;
                if (isFallback) _fallbackHandoffCount++;
            }

            // Apply static Lock Screen asynchronously with timeout; never claim it appeared before Winlogon.
            var swApply = Stopwatch.StartNew();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            timeoutCts.CancelAfter(_applyTimeout);

            var applyTask = _applyLockImageAsync(cachedFrame.ImagePath, timeoutCts.Token);
            var delayTask = Task.Delay(_applyTimeout, cts.Token);
            var completed = await Task.WhenAny(applyTask, delayTask).ConfigureAwait(false);
            swApply.Stop();

            if (cts.IsCancellationRequested)
            {
                lock (_sync)
                {
                    _cancelledHandoffCount++;
                    _lastImageApplyDurationMs = swApply.ElapsedMilliseconds;
                    _lastHandoffResult = "Cancelled during rapid unlock.";
                }
                return;
            }

            if (completed != applyTask || (!cts.IsCancellationRequested && timeoutCts.IsCancellationRequested))
            {
                timeoutCts.Cancel();
                lock (_sync)
                {
                    _timedOutHandoffCount++;
                    _lastImageApplyDurationMs = swApply.ElapsedMilliseconds;
                    _lastHandoffResult = $"Timed out after {swApply.ElapsedMilliseconds} ms applying cached frame (SessionLock does not guarantee completion before Winlogon).";
                }
                AppLogger.Warn("ChimeraSync", _lastHandoffResult);
                return;
            }

            var applyResult = await applyTask.ConfigureAwait(false);
            lock (_sync)
            {
                _lastImageApplyDurationMs = swApply.ElapsedMilliseconds;
                if (applyResult.Status == LockScreenApplyStatus.Failed)
                {
                    _failedHandoffCount++;
                    _lastHandoffResult = $"LockScreen update failed: {applyResult.Message}";
                    AppLogger.Warn("ChimeraSync", _lastHandoffResult);
                }
                else
                {
                    string prefix = isFallback ? "FallbackCached" : "FreshCached";
                    _lastHandoffResult = $"{prefix}/{applyResult.Status} (age={ageMs}ms, apply={swApply.ElapsedMilliseconds}ms; completion before Winlogon not guaranteed).";
                    AppLogger.Info("ChimeraSync", _lastHandoffResult);
                }
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _cancelledHandoffCount++;
                _lastHandoffResult = "Cancelled during rapid unlock.";
            }
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                _failedHandoffCount++;
                _lastHandoffResult = $"Handoff error: {ex.Message}";
            }
            AppLogger.Warn("ChimeraSync", $"SessionLock handoff error: {ex.Message}");
        }
        finally
        {
            swTotal.Stop();
            lock (_sync) { _lastLockTransitionMs = swTotal.ElapsedMilliseconds; }
        }
    }

    public Task HandleSessionUnlockAsync()
    {
        long? resumePos;
        lock (_sync)
        {
            if (_disposed) return Task.CompletedTask;
            if (!_isLocked)
            {
                _dupUnlockIgnored++;
                return Task.CompletedTask;
            }

            _isLocked = false;
            _unlockCount++;
            _activeLockCts?.Cancel();
            resumePos = _lastPositionMs > 0 ? _lastPositionMs : null;
        }

        var sw = Stopwatch.StartNew();
        try
        {
            _resumePlayback(resumePos);
        }
        finally
        {
            sw.Stop();
            lock (_sync) { _lastUnlockTransitionMs = sw.ElapsedMilliseconds; }
            AppLogger.Info("ChimeraSync", $"SessionUnlock resumed playback in {sw.ElapsedMilliseconds} ms.");
        }
        return Task.CompletedTask;
    }

    public void HandlePowerSuspend()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _isSuspended = true;
            _sleepCount++;
            _activeLockCts?.Cancel();
            var (_, posMs) = _getPlaybackState();
            _lastPositionMs = posMs;
        }
        _pausePlayback();
        AppLogger.Info("ChimeraSync", "PowerModes.Suspend: desktop playback suspended.");
    }

    public void HandlePowerResume()
    {
        bool locked;
        long? resumePos;
        lock (_sync)
        {
            if (_disposed) return;
            _isSuspended = false;
            _resumeCount++;
            locked = _isLocked;
            resumePos = _lastPositionMs > 0 ? _lastPositionMs : null;
        }

        if (!locked)
        {
            _resumePlayback(resumePos);
            AppLogger.Info("ChimeraSync", "PowerModes.Resume: desktop playback resumed.");
        }
        else
        {
            AppLogger.Info("ChimeraSync", "PowerModes.Resume: session still locked; waiting for SessionUnlock.");
        }
    }

    private static Task<LockScreenApplyResult> DefaultApplyLockImageAsync(string jpgPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return WindowsLockScreenService.ApplyOrExportAsync(jpgPath, jpgPath, openSettingsIfManual: false);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _activeLockCts?.Cancel();
            _activeLockCts?.Dispose();
            _activeLockCts = null;
        }

        try { SystemEvents.SessionSwitch -= OnSystemSessionSwitch; } catch { }
        try { SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged; } catch { }
    }
}

internal static class DisplayMetricsHelper
{
    public static (int Width, int Height) GetPrimaryScreenPixels()
    {
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
        return (Math.Max(1280, w), Math.Max(720, h));
    }
}
