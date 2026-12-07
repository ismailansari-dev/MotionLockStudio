namespace MotionLockStudio.Services;

public enum DesktopHostMode
{
    None,
    WorkerW,
    FallbackBackdrop
}

public sealed record DesktopAttachResult(
    bool Success,
    DesktopHostMode Mode,
    IntPtr HostHandle,
    string Message,
    int? Win32Error = null);

/// <summary>
/// Isolates experimental Windows Explorer WorkerW hosting and safe fallback backdrop modes.
/// </summary>
public interface IDesktopHostService
{
    DesktopAttachResult Attach(IntPtr windowHandle, bool allowFallback);
    DesktopAttachResult AttachToBounds(IntPtr windowHandle, int x, int y, int width, int height, bool allowFallback);
    void UpdateBounds(IntPtr windowHandle);
    void DetachAndRestore(IntPtr windowHandle, IntPtr hostHandle, DesktopHostMode mode);
    bool AttachToPreviewHost(IntPtr windowHandle, IntPtr previewParentHandle);
}
