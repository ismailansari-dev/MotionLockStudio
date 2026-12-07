using MotionLockStudio.Models;

namespace MotionLockStudio.Services.Experimental;

/// <summary>
/// Isolated Windows-specific experimental Lock Screen renderer placeholder.
/// Enforces compatibility gating and safe native fallback; does NOT inject into LogonUI.exe or LockApp.exe.
/// </summary>
public sealed class WindowsExperimentalLockScreenRenderer : ILockScreenVideoRenderer
{
    private readonly AppSettings _settings;

    public LockScreenRendererState State { get; private set; } = LockScreenRendererState.Inactive;
    public string StatusMessage { get; private set; } = "Inactive (Native Windows Lock Screen active).";
    public bool IsVerifiedRuntimeSupported => false; // Not verified in isolated 26H2 VM yet.

    public WindowsExperimentalLockScreenRenderer(AppSettings settings)
    {
        _settings = settings;
    }

    public Task<bool> TryStartAsync(LockScreenRendererConfig config, CancellationToken ct = default)
    {
        if (!ExperimentalLockScreenGateService.ValidateVideoOrDisable(_settings))
        {
            State = LockScreenRendererState.FailedRestored;
            StatusMessage = _settings.ExperimentalLockLastFailure ?? "Invalid video path; native Lock Screen preserved.";
            return Task.FromResult(false);
        }

        var report = ExperimentalLockScreenGateService.EvaluateCompatibility(_settings);
        if (!report.CanActivate || !IsVerifiedRuntimeSupported)
        {
            State = LockScreenRendererState.GatedBlocked;
            StatusMessage = report.Summary;
            return Task.FromResult(false);
        }

        // Future isolated-VM-verified implementation hook point.
        State = LockScreenRendererState.GatedBlocked;
        StatusMessage = "System-level LogonUI rendering is not enabled in this build.";
        return Task.FromResult(false);
    }

    public Task RestoreNativeBackgroundAsync()
    {
        ExperimentalLockScreenGateService.DisableAndRestoreNative(_settings);
        State = LockScreenRendererState.Inactive;
        StatusMessage = "Native Windows Lock Screen background restored.";
        return Task.CompletedTask;
    }

    public void EmergencyDisable()
    {
        ExperimentalLockScreenGateService.DisableAndRestoreNative(_settings);
        State = LockScreenRendererState.Inactive;
        StatusMessage = "Emergency disable executed; native Windows Lock Screen preserved.";
    }

    public void Dispose()
    {
        if (State == LockScreenRendererState.Active)
        {
            EmergencyDisable();
        }
    }
}
