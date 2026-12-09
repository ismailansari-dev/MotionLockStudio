using System.IO;
using LibVLCSharp.Shared;

namespace MotionLockStudio.Services;

public enum HardwareDecodeRuntimeState
{
    Unknown,
    Active,
    SoftwareFallback,
    Unsupported
}

/// <summary>
/// Manages the shared LibVLC native runtime lifecycle and runtime decoder telemetry.
/// </summary>
public static class VlcEngineService
{
    private static readonly object SyncLock = new();
    private static readonly object LogLock = new();
    private static readonly Queue<string> RecentDecoderLogs = new();
    private static LibVLC? _instance;
    private static bool _initialized;
    private static bool _currentHwAccel = true;
    private static int _activePlayers;

    private static HardwareDecodeRuntimeState _hwRuntimeState = HardwareDecodeRuntimeState.Unknown;
    private static string _selectedDecoderName = "Unknown";
    private static string _selectedVoutName = "Unknown";

    public static int ActivePlayerCount => Volatile.Read(ref _activePlayers);
    public static bool IsHardwareAccelerationEnabled => _currentHwAccel;
    public static HardwareDecodeRuntimeState HardwareDecodeState => _hwRuntimeState;
    public static string SelectedDecoderName => _selectedDecoderName;
    public static string SelectedVoutName => _selectedVoutName;
    public static long LastInitDurationMs { get; private set; }

    public static IReadOnlyList<string> GetRecentDecoderLogs()
    {
        lock (LogLock)
        {
            return RecentDecoderLogs.ToArray();
        }
    }

    public static void ResetDecoderTelemetry(bool hwRequested, bool hwAvailable)
    {
        lock (LogLock)
        {
            RecentDecoderLogs.Clear();
            _selectedDecoderName = hwRequested ? "Pending" : "Software (Disabled by Policy)";
            _selectedVoutName = "Pending";
            if (!hwAvailable || !hwRequested)
            {
                _hwRuntimeState = !hwAvailable
                    ? HardwareDecodeRuntimeState.Unsupported
                    : HardwareDecodeRuntimeState.SoftwareFallback;
            }
            else
            {
                _hwRuntimeState = HardwareDecodeRuntimeState.Unknown;
            }
        }
    }

    public static void MarkSoftwareFallback(string reason)
    {
        lock (LogLock)
        {
            _hwRuntimeState = HardwareDecodeRuntimeState.SoftwareFallback;
            _selectedDecoderName = $"SoftwareFallback ({reason})";
        }
    }

    public static void RegisterActivePlayer() => Interlocked.Increment(ref _activePlayers);

    public static void UnregisterActivePlayer() => Interlocked.Decrement(ref _activePlayers);

    public static LibVLC GetOrCreate(bool hardwareAcceleration = true)
    {
        lock (SyncLock)
        {
            var swInit = System.Diagnostics.Stopwatch.StartNew();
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
            {
                swInit.Stop();
                return _instance;
            }

            if (_instance is not null && Volatile.Read(ref _activePlayers) == 0)
            {
                try { _instance.Dispose(); } catch { }
                _instance = null;
            }
            else if (_instance is not null)
            {
                swInit.Stop();
                return _instance;
            }

            var args = new List<string>
            {
                "--ignore-config",
                "--no-osd",
                "--no-snapshot-preview",
                "--no-video-title-show",
                "--file-caching=300",
                "--avcodec-threads=4",
                "--verbose=2"
            };

            if (hardwareAcceleration)
            {
                args.Add("--avcodec-hw=any");
                args.Add("--vout=direct3d11,direct3d9,any");
            }
            else
            {
                args.Add("--avcodec-hw=none");
            }

            _instance = new LibVLC(args.ToArray());
            _instance.Log += OnLibVlcLog;
            _currentHwAccel = hardwareAcceleration;
            swInit.Stop();
            LastInitDurationMs = swInit.ElapsedMilliseconds;
            AppLogger.Info("VlcEngine", $"Initialized LibVLC (hwAccel={hardwareAcceleration}) in {LastInitDurationMs} ms.");
            return _instance;
        }
    }

    private static void OnLibVlcLog(object? sender, LogEventArgs e)
    {
        ProcessLogLine(e.Module ?? string.Empty, e.Message ?? string.Empty, e.Level);
    }

    public static void ProcessLogLine(string mod, string msg, LogLevel level = LogLevel.Debug)
    {
        if (!mod.Contains("avcodec", StringComparison.OrdinalIgnoreCase) &&
            !mod.Contains("d3d11", StringComparison.OrdinalIgnoreCase) &&
            !mod.Contains("dxva", StringComparison.OrdinalIgnoreCase) &&
            !mod.Contains("vout", StringComparison.OrdinalIgnoreCase) &&
            !msg.Contains("video output", StringComparison.OrdinalIgnoreCase) &&
            !msg.Contains("direct3d11", StringComparison.OrdinalIgnoreCase) &&
            !msg.Contains("direct3d9", StringComparison.OrdinalIgnoreCase) &&
            !msg.Contains("hardware", StringComparison.OrdinalIgnoreCase) &&
            !msg.Contains("D3D11", StringComparison.OrdinalIgnoreCase) &&
            !msg.Contains("DXVA", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (LogLock)
        {
            if (RecentDecoderLogs.Count >= 40)
                RecentDecoderLogs.Dequeue();
            RecentDecoderLogs.Enqueue($"[{level}] [{mod}] {AppLogger.RedactPersonalPaths(msg)}");

            if (msg.Contains("Using D3D11VA", StringComparison.OrdinalIgnoreCase))
            {
                _selectedDecoderName = "D3D11VA";
                _hwRuntimeState = HardwareDecodeRuntimeState.Active;
            }
            else if (msg.Contains("Using DXVA2", StringComparison.OrdinalIgnoreCase))
            {
                _selectedDecoderName = "DXVA2";
                _hwRuntimeState = HardwareDecodeRuntimeState.Active;
            }
            else if (msg.Contains("using video output display module \"direct3d11\"", StringComparison.OrdinalIgnoreCase) ||
                     (mod.Equals("direct3d11", StringComparison.OrdinalIgnoreCase) &&
                      (msg.Contains("D3D11", StringComparison.OrdinalIgnoreCase) || msg.Contains("display", StringComparison.OrdinalIgnoreCase))))
            {
                _selectedVoutName = "direct3d11";
            }
            else if (msg.Contains("using video output display module \"direct3d9\"", StringComparison.OrdinalIgnoreCase) ||
                     (mod.Equals("direct3d9", StringComparison.OrdinalIgnoreCase) &&
                      (msg.Contains("D3D9", StringComparison.OrdinalIgnoreCase) || msg.Contains("display", StringComparison.OrdinalIgnoreCase))))
            {
                _selectedVoutName = "direct3d9";
            }
            else if (msg.Contains("cannot use hardware", StringComparison.OrdinalIgnoreCase) ||
                     msg.Contains("falling back to software", StringComparison.OrdinalIgnoreCase) ||
                     msg.Contains("hardware acceleration failed", StringComparison.OrdinalIgnoreCase))
            {
                _hwRuntimeState = HardwareDecodeRuntimeState.SoftwareFallback;
                _selectedDecoderName = "SoftwareFallback";
            }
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
                if (_instance is not null)
                {
                    _instance.Log -= OnLibVlcLog;
                    _instance.Dispose();
                }
                _instance = null;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("VlcEngine", $"Error disposing LibVLC: {ex.Message}");
            }
        }
    }
}
