namespace MotionLockStudio.Services.Experimental;

public enum LogonUiSceneState
{
    Unknown,
    LockScreen,
    CredentialPrompt,
    ShutdownMessage,
    MissingElements
}

public sealed record LogonUiElementSnapshot(
    bool HasLockLogonImage,
    bool HasSwapLockLogonImage,
    bool HasLockScreenUserControl,
    bool HasRequestCredentialUserControl,
    bool HasDisplayMessageUserControl)
{
    public bool HasAnyBackgroundImage => HasLockLogonImage || HasSwapLockLogonImage;
}

/// <summary>
/// Clean-room state machine modeling native Windows 11 LogonUI scene transitions and
/// original-background restoration without injecting into LogonUI.exe or LockApp.exe.
/// </summary>
public sealed class CleanRoomLogonUiTargetAdapter : IXamlBackgroundTarget
{
    private readonly IXamlBackgroundTarget _innerTarget;
    private readonly bool _hideOnShutdown;
    private bool _temporarilyRestoredForShutdown;

    public bool IsAttached => _innerTarget.IsAttached;
    public LogonUiSceneState CurrentScene { get; private set; } = LogonUiSceneState.Unknown;
    public bool PreservesCredentialControls => true;

    public CleanRoomLogonUiTargetAdapter(IXamlBackgroundTarget innerTarget, bool hideOnShutdown = true)
    {
        _innerTarget = innerTarget ?? throw new ArgumentNullException(nameof(innerTarget));
        _hideOnShutdown = hideOnShutdown;
    }

    public LogonUiSceneState EvaluateScene(LogonUiElementSnapshot snapshot, bool isShuttingDown = false)
    {
        if (!snapshot.HasAnyBackgroundImage && !snapshot.HasDisplayMessageUserControl)
        {
            CurrentScene = LogonUiSceneState.MissingElements;
            return CurrentScene;
        }

        if (snapshot.HasDisplayMessageUserControl || isShuttingDown)
        {
            CurrentScene = LogonUiSceneState.ShutdownMessage;
            if (_hideOnShutdown && IsAttached && !_temporarilyRestoredForShutdown)
            {
                _innerTarget.RestoreOriginalState();
                _temporarilyRestoredForShutdown = true;
            }
            return CurrentScene;
        }

        if (_temporarilyRestoredForShutdown)
        {
            _temporarilyRestoredForShutdown = false;
            _innerTarget.CaptureOriginalState();
        }

        CurrentScene = snapshot.HasRequestCredentialUserControl && !snapshot.HasLockScreenUserControl
            ? LogonUiSceneState.CredentialPrompt
            : LogonUiSceneState.LockScreen;

        return CurrentScene;
    }

    public bool CaptureOriginalState() => _innerTarget.CaptureOriginalState();

    public bool ApplyFrame(int width, int height, ReadOnlySpan<byte> bgraPixels)
    {
        if (CurrentScene == LogonUiSceneState.ShutdownMessage && _hideOnShutdown)
            return true; // Intentionally preserve native background during shutdown/restart status screen.

        return _innerTarget.ApplyFrame(width, height, bgraPixels);
    }

    public bool RestoreOriginalState()
    {
        _temporarilyRestoredForShutdown = false;
        return _innerTarget.RestoreOriginalState();
    }
}
