using MotionLockStudio.Models;

namespace MotionLockStudio.Services;

public enum RotationState
{
    Stopped,
    Running,
    Paused
}

/// <summary>
/// Single-instance background wallpaper rotation scheduler supporting Sequential and Shuffle order
/// across mixed photo and video playlists without blocking the UI thread.
/// </summary>
public sealed class WallpaperRotationService : IDisposable
{
    private readonly object _sync = new();
    private readonly Random _rng = new();
    private int _isAdvancing;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private List<MediaLibraryItem> _playlist = new();
    private int _currentIndex = -1;
    private string _order = "Sequential";
    private TimeSpan _interval = TimeSpan.FromMinutes(15);
    private Func<MediaLibraryItem, Task>? _onSwitchAsync;

    public RotationState State { get; private set; } = RotationState.Stopped;
    public MediaLibraryItem? CurrentItem { get; private set; }
    public event Action<RotationState, MediaLibraryItem?>? StatusChanged;

    public void Start(
        IReadOnlyList<MediaLibraryItem> playlist,
        string order,
        TimeSpan interval,
        Func<MediaLibraryItem, Task> onSwitchAsync,
        bool triggerImmediately = true)
    {
        Stop();

        var valid = playlist.Where(i => i.IsAvailable).ToList();
        if (valid.Count == 0)
            throw new InvalidOperationException("Add at least one available photo or video to the rotation playlist.");

        lock (_sync)
        {
            _playlist = valid;
            _order = order == "Shuffle" ? "Shuffle" : "Sequential";
            _interval = interval < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMinutes(1) : interval;
            _onSwitchAsync = onSwitchAsync;
            _currentIndex = -1;
            State = RotationState.Running;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            _loopTask = Task.Run(() => RunLoopAsync(triggerImmediately, token), token);
        }

        AppLogger.Info("Rotation", $"Started wallpaper rotation ({_order}, interval={_interval}, items={valid.Count}).");
        StatusChanged?.Invoke(State, CurrentItem);
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (State != RotationState.Running) return;
            State = RotationState.Paused;
        }
        AppLogger.Info("Rotation", "Paused wallpaper rotation.");
        StatusChanged?.Invoke(State, CurrentItem);
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (State != RotationState.Paused) return;
            State = RotationState.Running;
        }
        AppLogger.Info("Rotation", "Resumed wallpaper rotation.");
        StatusChanged?.Invoke(State, CurrentItem);
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _cts;
            _cts = null;
            State = RotationState.Stopped;
            CurrentItem = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        StatusChanged?.Invoke(State, null);
    }

    public void UpdateOrder(string order)
    {
        lock (_sync)
        {
            _order = order == "Shuffle" ? "Shuffle" : "Sequential";
        }
    }

    public async Task AdvanceNowAsync()
    {
        if (Interlocked.CompareExchange(ref _isAdvancing, 1, 0) != 0)
            return;

        try
        {
            var next = SelectNextAvailableItem();
            if (next is null)
            {
                AppLogger.Warn("Rotation", "No available media items remain in rotation playlist; stopping rotation.");
                Stop();
                return;
            }
            if (_onSwitchAsync is null) return;

            CurrentItem = next;
            await _onSwitchAsync(next);
            StatusChanged?.Invoke(State, CurrentItem);
        }
        finally
        {
            Interlocked.Exchange(ref _isAdvancing, 0);
        }
    }

    public async Task AdvancePreviousAsync()
    {
        if (Interlocked.CompareExchange(ref _isAdvancing, 1, 0) != 0)
            return;

        try
        {
            var prev = SelectPreviousAvailableItem();
            if (prev is null)
            {
                AppLogger.Warn("Rotation", "No available media items remain in rotation playlist; stopping rotation.");
                Stop();
                return;
            }
            if (_onSwitchAsync is null) return;

            CurrentItem = prev;
            await _onSwitchAsync(prev);
            StatusChanged?.Invoke(State, CurrentItem);
        }
        finally
        {
            Interlocked.Exchange(ref _isAdvancing, 0);
        }
    }

    public MediaLibraryItem? SelectPreviousAvailableItem()
    {
        lock (_sync)
        {
            var available = _playlist.Where(i => i.IsAvailable).ToList();
            if (available.Count == 0) return null;
            if (available.Count == 1)
            {
                _currentIndex = 0;
                return available[0];
            }

            _currentIndex = (_currentIndex - 1 + available.Count) % available.Count;
            return available[_currentIndex];
        }
    }

    private async Task RunLoopAsync(bool triggerImmediately, CancellationToken token)
    {
        try
        {
            if (triggerImmediately)
                await AdvanceNowAsync();

            using var timer = new PeriodicTimer(_interval);
            while (await timer.WaitForNextTickAsync(token))
            {
                if (State != RotationState.Running)
                    continue;

                await AdvanceNowAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on Stop()
        }
        catch (Exception ex)
        {
            AppLogger.Error("Rotation", "Rotation background loop error.", ex);
        }
    }

    public MediaLibraryItem? SelectNextAvailableItem()
    {
        lock (_sync)
        {
            var available = _playlist.Where(i => i.IsAvailable).ToList();
            if (available.Count == 0) return null;

            if (available.Count == 1)
            {
                _currentIndex = 0;
                return available[0];
            }

            if (_order == "Shuffle")
            {
                int nextIdx;
                do
                {
                    nextIdx = _rng.Next(available.Count);
                } while (nextIdx == _currentIndex);

                _currentIndex = nextIdx;
                return available[nextIdx];
            }

            _currentIndex = (_currentIndex + 1) % available.Count;
            return available[_currentIndex];
        }
    }

    public void Dispose()
    {
        Stop();
        _loopTask = null;
    }
}
