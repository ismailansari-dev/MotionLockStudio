using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using MotionLockStudio.Models;

namespace MotionLockStudio.Services.Experimental;

public sealed record RendererBenchmarkMetrics(
    long DecodedFrames,
    long PresentedFrames,
    long DroppedFrames,
    double DecoderThroughputFps,
    double PresentedFps,
    double AvgFrameIntervalMs,
    double P95FrameIntervalMs,
    double MaxFrameIntervalMs,
    double AvgDecodeMs);

/// <summary>
/// Orchestrates decoder lifecycle, zero-copy triple-buffered frame synchronization with backpressure,
/// CompositionTarget.Rendering / paced UI presentation, fail-safe teardown, and original-background restoration.
/// </summary>
public sealed class ExperimentalLockScreenSessionController : IDisposable
{
    private readonly AppSettings _settings;
    private readonly ILockScreenFrameSource _frameSource;
    private readonly IXamlBackgroundTarget _xamlTarget;
    private LockScreenFrameRingBuffer? _ringBuffer;
    private CancellationTokenSource? _loopCts;
    private Task? _decoderTask;
    private Dispatcher? _uiDispatcher;
    private EventHandler? _renderingHandler;
    private bool _disposed;

    private readonly Stopwatch _sessionClock = new();
    private long _lastPresentTimestampTicks;
    private double _intervalSumMs;
    private double _maxIntervalMs;
    private long _intervalSamples;
    private readonly List<double> _recentIntervalsMs = new(2048);
    private double _decodeSumMs;
    private long _decodeSamples;

    public LockScreenRendererState State { get; private set; } = LockScreenRendererState.Inactive;
    public string LastStatus { get; private set; } = "Inactive";
    public long DecodedFrames { get; private set; }
    public long PresentedFrames { get; private set; }
    public long DroppedFrames => _ringBuffer?.DroppedFrames ?? 0;

    public ExperimentalLockScreenSessionController(
        AppSettings settings,
        ILockScreenFrameSource frameSource,
        IXamlBackgroundTarget xamlTarget)
    {
        _settings = settings;
        _frameSource = frameSource;
        _xamlTarget = xamlTarget;
    }

    public bool StartSession(LockScreenRendererConfig config)
    {
        if (_disposed) return false;

        if (!ExperimentalLockScreenGateService.ValidateVideoOrDisable(_settings))
        {
            FailAndRestore(_settings.ExperimentalLockLastFailure ?? "Invalid video path.");
            return false;
        }

        if (!_xamlTarget.CaptureOriginalState())
        {
            FailAndRestore("Target XAML background element was not found or rejected capture.");
            return false;
        }

        if (!_frameSource.Open(config.VideoPath, config.Profile, config.HardwareDecode, out var openError))
        {
            ExperimentalLockScreenGateService.RecordDecoderFailure(_settings, openError);
            FailAndRestore(openError);
            return false;
        }

        _ringBuffer?.Dispose();
        _ringBuffer = new LockScreenFrameRingBuffer(_frameSource.TargetWidth, _frameSource.TargetHeight);
        DecodedFrames = 0;
        PresentedFrames = 0;
        _lastPresentTimestampTicks = 0;
        _intervalSumMs = 0;
        _maxIntervalMs = 0;
        _intervalSamples = 0;
        _recentIntervalsMs.Clear();
        _decodeSumMs = 0;
        _decodeSamples = 0;
        _sessionClock.Restart();

        State = LockScreenRendererState.Active;
        LastStatus = $"Active ({_frameSource.TargetWidth}x{_frameSource.TargetHeight})";
        return true;
    }

    public bool StartPacedBackgroundLoop(Dispatcher uiDispatcher, LockScreenRendererConfig config, int maxFps = 30)
    {
        if (!StartSession(config))
            return false;

        int fps = Math.Clamp(maxFps, 1, 60);
        int intervalMs = Math.Max(16, 1000 / fps);

        _uiDispatcher = uiDispatcher;
        _loopCts = new CancellationTokenSource();
        var token = _loopCts.Token;

        _decoderTask = Task.Run(() => RunDecoderLoop(config.Loop, intervalMs, token), token);

        _renderingHandler = (_, _) => PresentLatestBufferedFrame();
        CompositionTarget.Rendering += _renderingHandler;

        return true;
    }

    public RendererBenchmarkMetrics GetMetricsSnapshot()
    {
        double elapsedSec = Math.Max(0.001, _sessionClock.Elapsed.TotalSeconds);
        double avgInterval = _intervalSamples > 0 ? _intervalSumMs / _intervalSamples : 0;
        double avgDecode = _decodeSamples > 0 ? _decodeSumMs / _decodeSamples : 0;
        double p95 = 0;
        if (_recentIntervalsMs.Count > 0)
        {
            var sorted = _recentIntervalsMs.ToArray();
            Array.Sort(sorted);
            int idx = Math.Clamp((int)Math.Ceiling(sorted.Length * 0.95) - 1, 0, sorted.Length - 1);
            p95 = sorted[idx];
        }
        return new RendererBenchmarkMetrics(
            DecodedFrames,
            PresentedFrames,
            DroppedFrames,
            DecodedFrames / elapsedSec,
            PresentedFrames / elapsedSec,
            avgInterval,
            p95,
            _maxIntervalMs,
            avgDecode);
    }

    private void RunDecoderLoop(bool loop, int frameIntervalMs, CancellationToken token)
    {
        var sw = Stopwatch.StartNew();
        long nextTickMs = 0;

        while (!token.IsCancellationRequested && State == LockScreenRendererState.Active)
        {
            var rb = _ringBuffer;
            if (rb is null) break;

            rb.WaitForBackpressure(frameIntervalMs * 2, token);
            if (token.IsCancellationRequested) break;

            var writeSlot = rb.AcquireWriteSlot();
            long decStart = Stopwatch.GetTimestamp();
            if (!_frameSource.TryReadNextFrame(writeSlot, out bool eos))
            {
                if (token.IsCancellationRequested) break;

                if (eos && loop && _frameSource.Rewind() && _frameSource.TryReadNextFrame(writeSlot, out _))
                {
                    // Looped cleanly
                }
                else
                {
                    ExperimentalLockScreenGateService.RecordDecoderFailure(_settings, "Decoder failed to produce next frame.");
                    FailAndRestore("Decoder stopped producing frames; restored native background.");
                    break;
                }
            }

            double decMs = (Stopwatch.GetTimestamp() - decStart) * 1000.0 / Stopwatch.Frequency;
            _decodeSumMs += decMs;
            _decodeSamples++;
            rb.CommitWriteSlot();
            DecodedFrames++;

            nextTickMs += frameIntervalMs;
            long delay = nextTickMs - sw.ElapsedMilliseconds;
            if (delay > 1)
            {
                token.WaitHandle.WaitOne((int)Math.Min(delay, 250));
            }
            else if (delay < -frameIntervalMs * 4)
            {
                nextTickMs = sw.ElapsedMilliseconds;
            }
        }
    }

    public bool PresentLatestBufferedFrame()
    {
        if (State != LockScreenRendererState.Active || _ringBuffer is null)
            return false;

        if (!_ringBuffer.TryBeginReadLatest(out var frameSpan, out _))
            return false;

        bool applied;
        try
        {
            applied = _xamlTarget.ApplyFrame(_frameSource.TargetWidth, _frameSource.TargetHeight, frameSpan);
        }
        finally
        {
            _ringBuffer.EndReadLatest();
        }

        if (!applied)
        {
            FailAndRestore("XAML target rejected frame update; restored native background.");
            return false;
        }

        long nowTicks = Stopwatch.GetTimestamp();
        if (_lastPresentTimestampTicks > 0)
        {
            double deltaMs = (nowTicks - _lastPresentTimestampTicks) * 1000.0 / Stopwatch.Frequency;
            _intervalSumMs += deltaMs;
            _intervalSamples++;
            if (_recentIntervalsMs.Count >= 2048)
                _recentIntervalsMs.RemoveAt(0);
            _recentIntervalsMs.Add(deltaMs);
            if (deltaMs > _maxIntervalMs) _maxIntervalMs = deltaMs;
        }
        _lastPresentTimestampTicks = nowTicks;

        PresentedFrames++;
        return true;
    }

    public bool StepDecoderAndPresent(bool loop = true)
    {
        if (State != LockScreenRendererState.Active || _ringBuffer is null)
            return false;

        var writeSlot = _ringBuffer.AcquireWriteSlot();
        if (!_frameSource.TryReadNextFrame(writeSlot, out bool eos))
        {
            if (eos && loop && _frameSource.Rewind() && _frameSource.TryReadNextFrame(writeSlot, out _))
            {
                // Looped cleanly
            }
            else
            {
                ExperimentalLockScreenGateService.RecordDecoderFailure(_settings, "Decoder failed to produce next frame.");
                FailAndRestore("Decoder stopped producing frames; restored native background.");
                return false;
            }
        }

        _ringBuffer.CommitWriteSlot();
        DecodedFrames++;
        return PresentLatestBufferedFrame();
    }

    public void StopAndRestore()
    {
        if (_renderingHandler is not null)
        {
            var handler = _renderingHandler;
            _renderingHandler = null;
            if (_uiDispatcher is not null && !_uiDispatcher.CheckAccess())
                _uiDispatcher.BeginInvoke(() => CompositionTarget.Rendering -= handler);
            else
                CompositionTarget.Rendering -= handler;
        }

        try { _loopCts?.Cancel(); } catch { }
        if (_frameSource is NativeMediaFoundationFrameSource native)
            native.Cancel();

        try { _decoderTask?.Wait(TimeSpan.FromMilliseconds(2500)); } catch { }
        _decoderTask = null;
        _loopCts?.Dispose();
        _loopCts = null;

        _xamlTarget.RestoreOriginalState();
        _ringBuffer?.Dispose();
        _ringBuffer = null;
        State = LockScreenRendererState.Inactive;
        LastStatus = "Stopped; native background restored.";
    }

    private void FailAndRestore(string reason)
    {
        if (_renderingHandler is not null)
        {
            var handler = _renderingHandler;
            _renderingHandler = null;
            if (_uiDispatcher is not null && !_uiDispatcher.CheckAccess())
                _uiDispatcher.BeginInvoke(() => CompositionTarget.Rendering -= handler);
            else
                CompositionTarget.Rendering -= handler;
        }
        try { _loopCts?.Cancel(); } catch { }
        _xamlTarget.RestoreOriginalState();
        _ringBuffer?.Reset();
        State = LockScreenRendererState.FailedRestored;
        LastStatus = reason;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAndRestore();
        _frameSource.Dispose();
    }
}
