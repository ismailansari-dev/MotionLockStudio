namespace MotionLockStudio.Services.Experimental;

/// <summary>
/// Bounded triple-buffered BGRA32 ring buffer with zero-copy slot leasing
/// and consumer-driven backpressure to eliminate redundant copies and wasted decodes.
/// </summary>
public sealed class LockScreenFrameRingBuffer : IDisposable
{
    private readonly object _sync = new();
    private readonly int _width;
    private readonly int _height;
    private readonly int _byteLength;
    private readonly byte[][] _slots;
    private readonly AutoResetEvent _consumedSignal = new(true);

    private int _writeIndex = 0;
    private int _readyIndex = -1;
    private int _readingIndex = -1;
    private long _sequence = 0;
    private long _lastConsumedSequence = 0;
    private long _droppedFrames = 0;

    public int Width => _width;
    public int Height => _height;
    public int ByteLength => _byteLength;
    public long DroppedFrames { get { lock (_sync) return _droppedFrames; } }
    public long PublishedFrames { get { lock (_sync) return _sequence; } }

    public LockScreenFrameRingBuffer(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Frame buffer dimensions must be positive.");

        _width = width;
        _height = height;
        _byteLength = checked(width * height * 4);
        _slots = [new byte[_byteLength], new byte[_byteLength], new byte[_byteLength]];
    }

    public bool WaitForBackpressure(int timeoutMs, CancellationToken token)
    {
        lock (_sync)
        {
            if (_readyIndex == -1 || _sequence == _lastConsumedSequence)
                return true;
        }
        int idx = WaitHandle.WaitAny([_consumedSignal, token.WaitHandle], timeoutMs);
        return idx == 0;
    }

    public byte[] AcquireWriteSlot()
    {
        lock (_sync)
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                if (i != _readyIndex && i != _readingIndex)
                {
                    _writeIndex = i;
                    return _slots[i];
                }
            }
            return _slots[_writeIndex];
        }
    }

    public long CommitWriteSlot()
    {
        lock (_sync)
        {
            if (_readyIndex != -1 && _sequence > _lastConsumedSequence)
                _droppedFrames++;

            _readyIndex = _writeIndex;
            _sequence++;
            _consumedSignal.Reset();
            return _sequence;
        }
    }

    public long PublishFrame(ReadOnlySpan<byte> bgraPixels)
    {
        if (bgraPixels.Length != _byteLength)
            throw new ArgumentException($"Expected {_byteLength} bytes, got {bgraPixels.Length}.", nameof(bgraPixels));

        var slot = AcquireWriteSlot();
        bgraPixels.CopyTo(slot);
        return CommitWriteSlot();
    }

    public bool TryBeginReadLatest(out ReadOnlySpan<byte> frame, out long sequence)
    {
        lock (_sync)
        {
            if (_readyIndex == -1 || _sequence == _lastConsumedSequence)
            {
                frame = ReadOnlySpan<byte>.Empty;
                sequence = _lastConsumedSequence;
                return false;
            }

            _readingIndex = _readyIndex;
            _lastConsumedSequence = _sequence;
            sequence = _sequence;
            frame = _slots[_readingIndex];
            return true;
        }
    }

    public void EndReadLatest()
    {
        lock (_sync)
        {
            _readingIndex = -1;
        }
        _consumedSignal.Set();
    }

    public bool TryConsumeLatestFrame(byte[] destination, out long sequence)
    {
        if (destination.Length < _byteLength)
            throw new ArgumentException($"Destination buffer must be at least {_byteLength} bytes.", nameof(destination));

        if (!TryBeginReadLatest(out var span, out sequence))
            return false;

        try
        {
            span.CopyTo(destination);
            return true;
        }
        finally
        {
            EndReadLatest();
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _readyIndex = -1;
            _readingIndex = -1;
            _writeIndex = 0;
            _sequence = 0;
            _lastConsumedSequence = 0;
            _droppedFrames = 0;
        }
        _consumedSignal.Set();
    }

    public void Dispose()
    {
        _consumedSignal.Dispose();
    }
}
