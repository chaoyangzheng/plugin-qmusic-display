using System.Runtime.InteropServices;

namespace DesktopLyricsNative;

internal static unsafe class ScreenHelper
{
    public sealed record MonitorInfo(string DeviceName, int Left, int Top, int Width, int Height, bool IsPrimary)
    {
        public string Describe(int index)
            => $"屏幕 {index + 1}: {Width}×{Height}" + (IsPrimary ? " (主屏幕)" : string.Empty) + $"  位置({Left},{Top})";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public NativeMethods.RECT rcMonitor;
        public NativeMethods.RECT rcWork;
        public uint dwFlags;
        public fixed char szDevice[32];
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, NativeMethods.RECT* lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    private static List<MonitorInfo>? _collecting;

    public static List<MonitorInfo> GetAllMonitors()
    {
        var list = new List<MonitorInfo>();
        _collecting = list;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, EnumProc, IntPtr.Zero);
        _collecting = null;
        return list;
    }

    public static MonitorInfo GetMonitorForWindow(IntPtr hwnd)
    {
        IntPtr hm = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
        if (hm != IntPtr.Zero && GetMonitorInfoW(hm, ref mi))
        {
            return new MonitorInfo(
                new string(mi.szDevice).TrimEnd('\0'),
                mi.rcMonitor.Left, mi.rcMonitor.Top,
                mi.rcMonitor.Right - mi.rcMonitor.Left,
                mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                (mi.dwFlags & 1) != 0);
        }
        return new MonitorInfo("PRIMARY", 0, 0,
            NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN),
            NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN), true);
    }

    private static int EnumProc(IntPtr hMonitor, IntPtr hdcMonitor, NativeMethods.RECT* lprcMonitor, IntPtr dwData)
    {
        var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
        if (_collecting != null && GetMonitorInfoW(hMonitor, ref mi))
        {
            _collecting.Add(new MonitorInfo(
                new string(mi.szDevice).TrimEnd('\0'),
                mi.rcMonitor.Left, mi.rcMonitor.Top,
                mi.rcMonitor.Right - mi.rcMonitor.Left,
                mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                (mi.dwFlags & 1) != 0));
        }
        return 1;
    }
}
