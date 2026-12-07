namespace MotionLockStudio.Services.Experimental;

public enum LockScreenRenderProfile
{
    Profile720p,
    Profile1080p,
    Profile4K
}

public enum LockScreenRendererState
{
    Inactive,
    GatedBlocked,
    Active,
    FailedRestored
}

public sealed record LockScreenRendererConfig(
    string VideoPath,
    LockScreenRenderProfile Profile,
    bool HardwareDecode,
    bool Muted,
    bool Loop,
    int DimPercent);

/// <summary>
/// Abstraction separating MotionLock Studio's experimental Lock Screen video lifecycle
/// from any Windows-specific LogonUI/LockApp rendering implementation.
/// </summary>
public interface ILockScreenVideoRenderer : IDisposable
{
    LockScreenRendererState State { get; }
    string StatusMessage { get; }
    bool IsVerifiedRuntimeSupported { get; }

    Task<bool> TryStartAsync(LockScreenRendererConfig config, CancellationToken ct = default);
    Task RestoreNativeBackgroundAsync();
    void EmergencyDisable();
}
