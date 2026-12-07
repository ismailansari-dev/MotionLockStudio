namespace MotionLockStudio.Services.Experimental;

public interface ILockScreenFrameSource : IDisposable
{
    int TargetWidth { get; }
    int TargetHeight { get; }
    bool IsOpen { get; }

    bool Open(string videoPath, LockScreenRenderProfile profile, bool hardwareDecode, out string error);
    bool TryReadNextFrame(Span<byte> bgraDestination, out bool endOfStream);
    bool Rewind();
}

/// <summary>
/// Clean-room abstraction for the host XAML background Image element(s)
/// (e.g. LockLogonImage / SwapLockLogonImage), allowing full state-machine testing without LogonUI.exe.
/// </summary>
public interface IXamlBackgroundTarget
{
    bool IsAttached { get; }
    bool CaptureOriginalState();
    bool ApplyFrame(int width, int height, ReadOnlySpan<byte> bgraPixels);
    bool RestoreOriginalState();
}
