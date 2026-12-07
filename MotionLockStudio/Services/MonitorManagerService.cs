using System.Runtime.InteropServices;

namespace MotionLockStudio.Services;

public sealed record MonitorDisplayInfo(
    int Index,
    string DeviceName,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsPrimary)
{
    public string DisplayLabel =>
        $"Display {Index}{(IsPrimary ? " (Primary)" : string.Empty)} — {Width}×{Height}";
}

/// <summary>
/// Enumerates connected Windows displays using EnumDisplayMonitors / GetMonitorInfo
/// without requiring elevated privileges or invasive hooks.
/// </summary>
public static class MonitorManagerService
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    public static IReadOnlyList<MonitorDisplayInfo> GetMonitors()
    {
        var raw = new List<(string Device, int X, int Y, int W, int H, bool Primary)>();

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                int w = Math.Max(1, mi.rcMonitor.Right - mi.rcMonitor.Left);
                int h = Math.Max(1, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
                bool primary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
                raw.Add((mi.szDevice ?? string.Empty, mi.rcMonitor.Left, mi.rcMonitor.Top, w, h, primary));
            }
            return true;
        }, IntPtr.Zero);

        if (raw.Count == 0)
        {
            var (x, y, w, h) = WorkerWDesktopHostService.GetDesktopBounds(allMonitors: false);
            return new[] { new MonitorDisplayInfo(1, "DISPLAY1", x, y, w, h, true) };
        }

        return NormalizeAndOrder(raw);
    }

    public static IReadOnlyList<MonitorDisplayInfo> NormalizeAndOrder(
        IEnumerable<(string Device, int X, int Y, int W, int H, bool Primary)> raw)
    {
        // Order primary first, then left-to-right (including negative coordinates), top-to-bottom.
        var ordered = raw
            .OrderByDescending(m => m.Primary)
            .ThenBy(m => m.X)
            .ThenBy(m => m.Y)
            .ToList();

        var result = new List<MonitorDisplayInfo>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            var m = ordered[i];
            result.Add(new MonitorDisplayInfo(
                i + 1,
                string.IsNullOrWhiteSpace(m.Device) ? $"DISPLAY{i + 1}" : m.Device,
                m.X, m.Y, Math.Max(1, m.W), Math.Max(1, m.H), m.Primary));
        }

        return result;
    }
}
