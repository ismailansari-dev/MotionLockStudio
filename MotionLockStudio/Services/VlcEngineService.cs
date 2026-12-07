using System.IO;
using LibVLCSharp.Shared;

namespace MotionLockStudio.Services;

/// <summary>
/// Manages the shared LibVLC native runtime lifecycle.
/// </summary>
public static class VlcEngineService
{
    private static readonly object SyncLock = new();
    private static LibVLC? _instance;
    private static bool _initialized;
    private static bool _currentHwAccel = true;
    private static int _activePlayers;

    public static void RegisterActivePlayer() => Interlocked.Increment(ref _activePlayers);

    public static void UnregisterActivePlayer() => Interlocked.Decrement(ref _activePlayers);

    public static LibVLC GetOrCreate(bool hardwareAcceleration = true)
    {
        lock (SyncLock)
        {
            if (!_initialized)
            {
                var x64Dir = Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64");
                if (Directory.Exists(x64Dir))
                    Core.Initialize(x64Dir);
                else
                    Core.Initialize();
                _initialized = true;
            }

            if (_instance is not null && _currentHwAccel == hardwareAcceleration)
                return _instance;

            if (_instance is not null && Volatile.Read(ref _activePlayers) == 0)
            {
                try { _instance.Dispose(); } catch { }
                _instance = null;
            }
            else if (_instance is not null)
            {
                return _instance;
            }

            var args = new List<string>
            {
                "--no-osd",
                "--no-snapshot-preview",
                "--quiet"
            };

            if (hardwareAcceleration)
                args.Add("--avcodec-hw=any");
            else
                args.Add("--avcodec-hw=none");

            _instance = new LibVLC(args.ToArray());
            _currentHwAccel = hardwareAcceleration;
            AppLogger.Info("VlcEngine", $"Initialized LibVLC (hwAccel={hardwareAcceleration}).");
            return _instance;
        }
    }

    public static void Shutdown()
    {
        // Wait briefly for in-flight MediaPlayer background disposes to complete before freeing LibVLC.
        var deadline = Environment.TickCount64 + 1500;
        while (Volatile.Read(ref _activePlayers) > 0 && Environment.TickCount64 < deadline)
            Thread.Sleep(25);

        lock (SyncLock)
        {
            try
            {
                _instance?.Dispose();
                _instance = null;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("VlcEngine", $"Error disposing LibVLC: {ex.Message}");
            }
        }
    }
}
