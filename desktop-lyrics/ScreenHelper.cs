using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DesktopLyrics;

/// <summary>Physical-pixel window placement helpers (the app is PerMonitorV2 DPI aware).</summary>
internal static class ScreenHelper
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    public static RECT GetRect(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        GetWindowRect(hwnd, out var rect);
        return rect;
    }

    /// <summary>
    /// Places the window at an exact physical rectangle. Moving it onto the target monitor first lets Windows/WPF
    /// adopt that monitor's DPI before the final size is applied, so mixed-DPI setups end up pixel-exact.
    /// </summary>
    public static void PlaceExact(Window window, int x, int y, int width, int height)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        SetWindowPos(hwnd, HWND_TOPMOST, x, y, 200, 200, SWP_NOACTIVATE);
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static void PlaceOnScreen(Window window, System.Windows.Forms.Screen screen)
        => PlaceExact(window, screen.Bounds.Left, screen.Bounds.Top, screen.Bounds.Width, screen.Bounds.Height);

    public static string Describe(System.Windows.Forms.Screen screen, int index)
        => $"屏幕 {index + 1}: {screen.Bounds.Width}×{screen.Bounds.Height}" +
           (screen.Primary ? " (主屏幕)" : string.Empty) +
           $"  位置({screen.Bounds.Left},{screen.Bounds.Top})";
}
