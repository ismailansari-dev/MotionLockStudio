using System.Runtime.InteropServices;

namespace MotionLockStudio.Services;

/// <summary>
/// Experimental Explorer WorkerW desktop hosting implementation.
/// Uses undocumented shell window hierarchy details that may vary across Windows 11 builds.
/// Never injects into LogonUI.exe, LockApp.exe, or authentication processes.
/// </summary>
public sealed class WorkerWDesktopHostService : IDesktopHostService
{
    public DesktopAttachResult Attach(IntPtr windowHandle, bool allowFallback)
    {
        bool allMonitors = string.Equals(SettingsStore.Load().DesktopMonitorMode, "AllMonitors", StringComparison.OrdinalIgnoreCase);
        var (x, y, width, height) = GetDesktopBounds(allMonitors);
        return AttachToBounds(windowHandle, allMonitors ? x : 0, allMonitors ? y : 0, width, height, allowFallback);
    }

    public DesktopAttachResult AttachToBounds(IntPtr windowHandle, int x, int y, int width, int height, bool allowFallback)
    {
        if (windowHandle == IntPtr.Zero || !NativeMethods.IsWindow(windowHandle))
        {
            return new DesktopAttachResult(false, DesktopHostMode.None, IntPtr.Zero,
                "Playback window handle is not valid.");
        }

        ApplyNonActivatingExtendedStyle(windowHandle);

        var workerW = TryFindWorkerW(out var findDiagnostic);

        if (workerW != IntPtr.Zero)
        {
            if (TryAttachToWorkerW(windowHandle, workerW, x, y, width, height, out var attachError, out var win32Code))
            {
                AppLogger.Info("DesktopHost", $"Attached playback window to experimental WorkerW (0x{workerW.ToInt64():X}) at ({x},{y}) {width}x{height}.");
                return new DesktopAttachResult(
                    true,
                    DesktopHostMode.WorkerW,
                    workerW,
                    $"Running in experimental WorkerW desktop mode ({width}x{height}).");
            }

            AppLogger.Warn("DesktopHost", $"WorkerW attach failed: {attachError}");
            if (!allowFallback)
            {
                return new DesktopAttachResult(false, DesktopHostMode.None, IntPtr.Zero,
                    attachError, win32Code);
            }
        }
        else
        {
            AppLogger.Warn("DesktopHost", $"WorkerW unavailable: {findDiagnostic}");
            if (!allowFallback)
            {
                return new DesktopAttachResult(false, DesktopHostMode.None, IntPtr.Zero,
                    findDiagnostic);
            }
        }

        // Safe fallback: bottom-most non-activating backdrop window on the configured display bounds.
        if (TryAttachFallback(windowHandle, x, y, width, height, out var fallbackError, out var fallbackCode))
        {
            AppLogger.Info("DesktopHost", $"Attached playback window using Fallback Backdrop mode at ({x},{y}) {width}x{height}.");
            return new DesktopAttachResult(
                true,
                DesktopHostMode.FallbackBackdrop,
                IntPtr.Zero,
                $"WorkerW unavailable; running in safe Fallback Backdrop mode ({width}x{height}).");
        }

        return new DesktopAttachResult(false, DesktopHostMode.None, IntPtr.Zero,
            fallbackError, fallbackCode);
    }

    public void UpdateBounds(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !NativeMethods.IsWindow(windowHandle))
            return;

        bool allMonitors = string.Equals(SettingsStore.Load().DesktopMonitorMode, "AllMonitors", StringComparison.OrdinalIgnoreCase);
        var (x, y, width, height) = GetDesktopBounds(allMonitors);
        NativeMethods.SetWindowPos(
            windowHandle,
            IntPtr.Zero,
            allMonitors ? x : 0,
            allMonitors ? y : 0,
            width,
            height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_SHOWWINDOW);
    }

    public void DetachAndRestore(IntPtr windowHandle, IntPtr hostHandle, DesktopHostMode mode)
    {
        try
        {
            if (windowHandle != IntPtr.Zero && NativeMethods.IsWindow(windowHandle))
            {
                // Hide before reparenting so DWM immediately drops the child surface from WorkerW.
                NativeMethods.ShowWindow(windowHandle, NativeMethods.SW_HIDE);
                if (mode == DesktopHostMode.WorkerW)
                {
                    NativeMethods.SetParent(windowHandle, IntPtr.Zero);
                }
            }

            uint rdwFlags = NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE |
                            NativeMethods.RDW_ALLCHILDREN | NativeMethods.RDW_UPDATENOW;

            if (hostHandle != IntPtr.Zero && NativeMethods.IsWindow(hostHandle))
            {
                NativeMethods.RedrawWindow(hostHandle, IntPtr.Zero, IntPtr.Zero, rdwFlags);
            }

            var progman = NativeMethods.FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                NativeMethods.RedrawWindow(progman, IntPtr.Zero, IntPtr.Zero, rdwFlags);
            }

            NativeMethods.InvalidateRect(IntPtr.Zero, IntPtr.Zero, true);
            AppLogger.Info("DesktopHost", $"Detached desktop host ({mode}) and refreshed desktop surface.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("DesktopHost", "Error while restoring desktop surface.", ex);
        }
    }

    public bool AttachToPreviewHost(IntPtr windowHandle, IntPtr previewParentHandle)
    {
        if (windowHandle == IntPtr.Zero || previewParentHandle == IntPtr.Zero)
            return false;

        if (!NativeMethods.IsWindow(windowHandle) || !NativeMethods.IsWindow(previewParentHandle))
            return false;

        if (!NativeMethods.GetClientRect(previewParentHandle, out var rect))
            return false;

        NativeMethods.SetParent(windowHandle, previewParentHandle);
        NativeMethods.SetWindowLongPtr(windowHandle, NativeMethods.GWL_STYLE,
            new IntPtr(NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE));

        var width = Math.Max(1, rect.Width);
        var height = Math.Max(1, rect.Height);
        return NativeMethods.SetWindowPos(
            windowHandle,
            IntPtr.Zero,
            0, 0, width, height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    private static IntPtr TryFindWorkerW(out string diagnostic)
    {
        var progman = NativeMethods.FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
        {
            diagnostic = $"Explorer Progman window was not found (Win32 error {Marshal.GetLastWin32Error()}).";
            return IntPtr.Zero;
        }

        // Send standard WorkerW spawn message; ignore non-fatal timeout if Explorer is busy.
        NativeMethods.SendMessageTimeout(
            progman,
            NativeMethods.WM_SPAWN_WORKER,
            new IntPtr(0xD),
            new IntPtr(0x1),
            NativeMethods.SMTO_NORMAL,
            1000,
            out _);

        IntPtr worker = IntPtr.Zero;
        NativeMethods.EnumWindows((topHandle, _) =>
        {
            var shellView = NativeMethods.FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shellView != IntPtr.Zero)
            {
                worker = NativeMethods.FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                return false;
            }
            return true;
        }, IntPtr.Zero);

        // Windows 11 24H2+ / 26xxx fallback check: WorkerW may be a direct child of Progman.
        if (worker == IntPtr.Zero)
        {
            var childShell = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (childShell != IntPtr.Zero)
            {
                worker = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            }
        }

        if (worker == IntPtr.Zero)
        {
            diagnostic = "Explorer WorkerW host window was not exposed on this Windows build.";
            return IntPtr.Zero;
        }

        diagnostic = string.Empty;
        return worker;
    }

    private static bool TryAttachToWorkerW(
        IntPtr windowHandle,
        IntPtr workerW,
        int x,
        int y,
        int width,
        int height,
        out string error,
        out int? win32Code)
    {
        var prevParent = NativeMethods.SetParent(windowHandle, workerW);
        var setParentErr = Marshal.GetLastWin32Error();
        if (prevParent == IntPtr.Zero && setParentErr != 0)
        {
            win32Code = setParentErr;
            error = $"SetParent to WorkerW failed (Win32 error {setParentErr}).";
            return false;
        }

        NativeMethods.SetWindowLongPtr(
            windowHandle,
            NativeMethods.GWL_STYLE,
            new IntPtr(NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE));

        if (!NativeMethods.SetWindowPos(
                windowHandle,
                IntPtr.Zero,
                x, y, width, height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED))
        {
            var posErr = Marshal.GetLastWin32Error();
            NativeMethods.SetParent(windowHandle, IntPtr.Zero);
            win32Code = posErr;
            error = $"SetWindowPos failed in WorkerW mode (Win32 error {posErr}).";
            return false;
        }

        win32Code = null;
        error = string.Empty;
        return true;
    }

    private static bool TryAttachFallback(
        IntPtr windowHandle,
        int x,
        int y,
        int width,
        int height,
        out string error,
        out int? win32Code)
    {
        NativeMethods.SetParent(windowHandle, IntPtr.Zero);
        NativeMethods.SetWindowLongPtr(
            windowHandle,
            NativeMethods.GWL_STYLE,
            new IntPtr(unchecked((long)NativeMethods.WS_POPUP) | NativeMethods.WS_VISIBLE));

        if (!NativeMethods.SetWindowPos(
                windowHandle,
                NativeMethods.HWND_BOTTOM,
                x, y, width, height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED))
        {
            var posErr = Marshal.GetLastWin32Error();
            win32Code = posErr;
            error = $"SetWindowPos failed in Fallback Backdrop mode (Win32 error {posErr}).";
            return false;
        }

        win32Code = null;
        error = string.Empty;
        return true;
    }

    private static void ApplyNonActivatingExtendedStyle(IntPtr windowHandle)
    {
        var exStyle = NativeMethods.GetWindowLongPtr(windowHandle, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(windowHandle, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public static (int X, int Y, int Width, int Height) GetDesktopBounds(bool allMonitors)
    {
        if (allMonitors)
        {
            int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
            int vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
            if (vw >= 640 && vh >= 480)
                return (vx, vy, vw, vh);
        }

        int pw = Math.Max(640, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN));
        int ph = Math.Max(480, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN));
        return (0, 0, pw, ph);
    }

    private static (int Width, int Height) GetPrimaryMonitorSize()
    {
        var (_, _, w, h) = GetDesktopBounds(allMonitors: false);
        return (w, h);
    }
}
