using System.Diagnostics;
using System.Windows;

namespace MotionLockStudio.Services;

public enum WallpaperLifecycleState
{
    Idle,
    Starting,
    Active,
    Stopping,
    Faulted
}

public sealed record WallpaperStopResult(
    bool Success,
    int WindowsClosed,
    int RemainingWindows,
    int RemainingActivePlayers,
    bool WallpaperRestored,
    long DurationMs,
    string Message);

/// <summary>
/// Centralized, idempotent lifecycle coordinator for starting, stopping, and emergency-recovering
/// desktop wallpaper playback across single-monitor, multi-monitor, and rotation workflows.
/// Never silently reports success if rendering windows or LibVLC players remain active.
/// </summary>
public sealed class WallpaperLifecycleCoordinator
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _startCts;
    private WallpaperLifecycleState _state = WallpaperLifecycleState.Idle;

    public WallpaperLifecycleState State => _state;

    public CancellationToken BeginStartOperation()
    {
        _startCts?.Cancel();
        _startCts?.Dispose();
        _startCts = new CancellationTokenSource();
        _state = WallpaperLifecycleState.Starting;
        return _startCts.Token;
    }

    public void MarkActive() => _state = WallpaperLifecycleState.Active;

    public async Task<WallpaperStopResult> StopWallpaperAsync(
        Func<IReadOnlyList<PlaybackWindow>> collectWindows,
        Action clearTrackedWindows,
        WallpaperRotationService? rotationService,
        PreLockFrameCacheService? preLockCache,
        bool restorePreviousWallpaper = false,
        bool forceShutdownVlc = false,
        IDesktopHostService? desktopHost = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        _startCts?.Cancel();

        await _gate.WaitAsync(ct).ConfigureAwait(true);
        try
        {
            _state = WallpaperLifecycleState.Stopping;

            try { rotationService?.Stop(); }
            catch (Exception ex) { AppLogger.Warn("Lifecycle", $"Error stopping rotation service: {ex.Message}"); }

            try { preLockCache?.NotifyMediaChanged(null); }
            catch (Exception ex) { AppLogger.Warn("Lifecycle", $"Error clearing pre-lock cache: {ex.Message}"); }

            var targets = new HashSet<PlaybackWindow>();
            foreach (var w in collectWindows())
            {
                if (w is not null) targets.Add(w);
            }

            // Also sweep Application.Current.Windows for any orphaned desktop PlaybackWindow instances.
            if (Application.Current is not null)
            {
                foreach (Window win in Application.Current.Windows.OfType<Window>().ToList())
                {
                    if (win is PlaybackWindow pw && pw.Mode == PlaybackMode.DesktopWallpaper)
                        targets.Add(pw);
                }
            }

            int closedCount = 0;
            var errors = new List<string>();

            foreach (var pw in targets)
            {
                try
                {
                    // Close() detaches WorkerW immediately and dispatches mp.Stop()/Dispose() to ThreadPool,
                    // avoiding UI-thread libvlc_media_player_stop() deadlocks (e.g. after Explorer/WorkerW restart).
                    pw.Close();
                    closedCount++;
                }
                catch (Exception ex)
                {
                    errors.Add(ex.Message);
                    AppLogger.Error("Lifecycle", "Error closing PlaybackWindow during StopWallpaperAsync.", ex);
                }
            }

            clearTrackedWindows();

            // Wait briefly for LibVLC background MediaPlayer disposal to complete.
            var deadline = Environment.TickCount64 + 2000;
            while (VlcEngineService.ActivePlayerCount > 0 && Environment.TickCount64 < deadline)
            {
                await Task.Delay(25, ct).ConfigureAwait(true);
            }

            if (forceShutdownVlc)
            {
                // Run libvlc_release off the UI thread with a bounded wait so exit never deadlocks on HWND/vout teardown.
                await Task.WhenAny(Task.Run(VlcEngineService.Shutdown), Task.Delay(1500, ct)).ConfigureAwait(true);
            }

            try
            {
                (desktopHost ?? new WorkerWDesktopHostService()).DetachAndRestore(IntPtr.Zero, IntPtr.Zero, DesktopHostMode.None);
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
                AppLogger.Warn("Lifecycle", $"Desktop surface refresh warning: {ex.Message}");
            }

            bool restored = false;
            string restoreMsg = string.Empty;
            if (restorePreviousWallpaper)
            {
                restored = StaticWallpaperService.RestorePreviousWallpaper(out restoreMsg);
                if (!restored) errors.Add(restoreMsg);
            }

            int remainingWindows = Application.Current?.Windows
                .OfType<PlaybackWindow>()
                .Count(w => w.Mode == PlaybackMode.DesktopWallpaper && w.IsLoaded) ?? 0;
            int remainingPlayers = VlcEngineService.ActivePlayerCount;

            bool success = remainingWindows == 0 && remainingPlayers == 0 && errors.Count == 0;
            _state = success ? WallpaperLifecycleState.Idle : WallpaperLifecycleState.Faulted;

            sw.Stop();
            string msg = success
                ? (restorePreviousWallpaper
                    ? $"Stopped {closedCount} wallpaper window(s) and restored previous desktop ({sw.ElapsedMilliseconds} ms). {restoreMsg}".Trim()
                    : $"Stopped {closedCount} wallpaper window(s) cleanly ({sw.ElapsedMilliseconds} ms).")
                : $"Partial cleanup: remainingWindows={remainingWindows}, remainingPlayers={remainingPlayers}. {string.Join("; ", errors)}";

            if (!success)
                AppLogger.Warn("Lifecycle", msg);
            else
                AppLogger.Info("Lifecycle", msg);

            return new WallpaperStopResult(
                success,
                closedCount,
                remainingWindows,
                remainingPlayers,
                restored,
                sw.ElapsedMilliseconds,
                msg);
        }
        finally
        {
            _gate.Release();
        }
    }
}
