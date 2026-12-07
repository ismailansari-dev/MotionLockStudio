using System.Runtime.InteropServices;

namespace MotionLockStudio.Services.Experimental;

/// <summary>
/// Managed ILockScreenFrameSource wrapper around the standalone C++ Media Foundation decoder (MotionLockDecoder.dll).
/// </summary>
public sealed class NativeMediaFoundationFrameSource : ILockScreenFrameSource
{
    private const string DllName = "MotionLockDecoder.dll";

    [StructLayout(LayoutKind.Sequential)]
    private struct MlsDecoderConfig
    {
        public int TargetWidth;
        public int TargetHeight;
        public int HardwareDecode;
        public int Loop;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MlsFrameInfo
    {
        public int Width;
        public int Height;
        public int StrideBytes;
        public long TimestampMs;
        public int EndOfStream;
    }

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private static extern int mls_decoder_open(
        string videoPath,
        ref MlsDecoderConfig config,
        out IntPtr outHandle,
        [Out] char[] errBuf,
        int errBufChars);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int mls_decoder_read_frame(
        IntPtr handle,
        ref byte outBgraBuffer,
        int bufferBytes,
        out MlsFrameInfo outInfo);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int mls_decoder_rewind(IntPtr handle);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void mls_decoder_cancel(IntPtr handle);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void mls_decoder_close(IntPtr handle);

    private IntPtr _handle = IntPtr.Zero;
    private bool _disposed;

    public int TargetWidth { get; private set; }
    public int TargetHeight { get; private set; }
    public long LastTimestampMs { get; private set; }
    public bool IsOpen => _handle != IntPtr.Zero && !_disposed;

    public bool Open(string videoPath, LockScreenRenderProfile profile, bool hardwareDecode, out string error)
    {
        CloseHandle();

        var (reqW, reqH) = profile switch
        {
            LockScreenRenderProfile.Profile1080p => (1920, 1080),
            LockScreenRenderProfile.Profile4K => (3840, 2160),
            _ => (1280, 720)
        };

        var cfg = new MlsDecoderConfig
        {
            TargetWidth = reqW,
            TargetHeight = reqH,
            HardwareDecode = hardwareDecode ? 1 : 0,
            Loop = 1
        };

        var errBuf = new char[512];
        try
        {
            int hr = mls_decoder_open(videoPath, ref cfg, out var handle, errBuf, errBuf.Length);
            if (hr != 0 || handle == IntPtr.Zero)
            {
                error = new string(errBuf).TrimEnd('\0');
                if (string.IsNullOrWhiteSpace(error))
                    error = $"Native decoder open failed (HRESULT=0x{hr:X8}).";
                return false;
            }

            _handle = handle;
            TargetWidth = reqW;
            TargetHeight = reqH;
            error = string.Empty;
            return true;
        }
        catch (DllNotFoundException)
        {
            error = "MotionLockDecoder.dll was not found. Build MotionLockStudio.NativeDecoder (Release|x64) first.";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Native decoder interop error: {ex.Message}";
            return false;
        }
    }

    public bool TryReadNextFrame(Span<byte> bgraDestination, out bool endOfStream)
    {
        endOfStream = false;
        if (!IsOpen || bgraDestination.IsEmpty)
            return false;

        int rc = mls_decoder_read_frame(
            _handle,
            ref MemoryMarshal.GetReference(bgraDestination),
            bgraDestination.Length,
            out var info);

        if (info.Width > 0 && info.Height > 0)
        {
            TargetWidth = info.Width;
            TargetHeight = info.Height;
        }
        LastTimestampMs = info.TimestampMs;
        endOfStream = info.EndOfStream != 0;
        return rc == 0;
    }

    public bool Rewind() => IsOpen && mls_decoder_rewind(_handle) == 0;

    public void Cancel()
    {
        if (_handle != IntPtr.Zero)
            mls_decoder_cancel(_handle);
    }

    private void CloseHandle()
    {
        if (_handle != IntPtr.Zero)
        {
            mls_decoder_close(_handle);
            _handle = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseHandle();
    }
}
