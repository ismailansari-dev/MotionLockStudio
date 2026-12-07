using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace MotionLockStudio.Services;

public sealed record DisplayCapabilityReport(
    int SessionId,
    bool IsSessionZero,
    bool IsUserInteractive,
    string WindowStationName,
    string DesktopName,
    bool IsDefaultInteractiveDesktop,
    bool HasRealDisplayAdapter,
    string DisplayAdapterName,
    bool IsDwmCompositionEnabled,
    bool CanCaptureScreen,
    bool IsPhysicalInteractiveSession,
    string Summary)
{
    public bool CanRunInAppBenchmark => !IsSessionZero && IsUserInteractive && HasRealDisplayAdapter;
}

/// <summary>
/// Performs independent session, desktop, display-adapter, DWM, and screen-capture checks
/// instead of relying solely on Graphics.CopyFromScreen.
/// </summary>
public static class DisplayCapabilityDiagnostics
{
    private const int UOI_NAME = 2;
    private const uint DISPLAY_DEVICE_ACTIVE = 0x00000001;

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetProcessWindowStation();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(
        IntPtr hObj, int nIndex, StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);

    [DllImport("dwmapi.dll")]
    private static extern int DwmIsCompositionEnabled(out bool pfEnabled);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    public static DisplayCapabilityReport Inspect()
    {
        int sessionId = Process.GetCurrentProcess().SessionId;
        bool isSessionZero = sessionId == 0;
        bool userInteractive = Environment.UserInteractive;

        string winsta = GetObjectName(GetProcessWindowStation());
        string desktop = GetObjectName(GetThreadDesktop(GetCurrentThreadId()));
        bool isDefaultDesktop =
            string.Equals(winsta, "WinSta0", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(desktop, "Default", StringComparison.OrdinalIgnoreCase);

        var (hasAdapter, adapterName) = QueryPrimaryDisplayAdapter();

        bool dwmEnabled = false;
        try { DwmIsCompositionEnabled(out dwmEnabled); } catch { }

        bool canCapture = TryScreenCaptureCheck();

        bool isPhysical = !isSessionZero && userInteractive && isDefaultDesktop && hasAdapter && dwmEnabled;

        string summary = isPhysical
            ? (canCapture
                ? $"Physical interactive desktop ({winsta}\\{desktop}, Session {sessionId}, {adapterName})."
                : $"Physical interactive desktop ({winsta}\\{desktop}, Session {sessionId}, {adapterName}); screen capture restricted.")
            : $"Non-default or isolated desktop ({winsta}\\{desktop}, Session {sessionId}, DWM={dwmEnabled}, Capture={canCapture}). Physical 30 FPS verification requires WinSta0\\Default.";

        return new DisplayCapabilityReport(
            sessionId,
            isSessionZero,
            userInteractive,
            winsta,
            desktop,
            isDefaultDesktop,
            hasAdapter,
            adapterName,
            dwmEnabled,
            canCapture,
            isPhysical,
            summary);
    }

    private static string GetObjectName(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return "Unknown";
        var sb = new StringBuilder(256);
        return GetUserObjectInformation(handle, UOI_NAME, sb, sb.Capacity, out _)
            ? sb.ToString()
            : "Unknown";
    }

    private static (bool HasAdapter, string Name) QueryPrimaryDisplayAdapter()
    {
        try
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
            {
                if ((dd.StateFlags & DISPLAY_DEVICE_ACTIVE) != 0)
                    return (true, string.IsNullOrWhiteSpace(dd.DeviceString) ? dd.DeviceName : dd.DeviceString);
                dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
            }
        }
        catch { }
        return (false, "None");
    }

    private static bool TryScreenCaptureCheck()
    {
        try
        {
            using var bmp = new Bitmap(8, 8);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(0, 0, 0, 0, bmp.Size);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
