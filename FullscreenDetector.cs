using System.Runtime.InteropServices;

namespace Notchion;

internal static class FullscreenDetector
{
    // The primary display starts at (0,0). Read both rectangles in native coordinates.
    public static bool CoversPrimaryDisplay()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == GetShellWindow() || IsZoomed(foreground))
            return false;

        // Extended frame bounds omit the invisible resize borders of maximized apps.
        const int extendedFrameBounds = 9;
        if (DwmGetWindowAttribute(foreground, extendedFrameBounds, out var bounds, Marshal.SizeOf<Rect>()) != 0 ||
            bounds.Left > 0 || bounds.Top > 0 ||
            bounds.Right < GetSystemMetrics(0) || bounds.Bottom < GetSystemMetrics(1))
            return false;

        // Explorer can put the wallpaper and desktop icons in a separate WorkerW.
        var name = new System.Text.StringBuilder(256);
        GetClassName(foreground, name, name.Capacity);
        return name.ToString() is not ("WorkerW" or "Progman" or "Shell_TrayWnd");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect bounds, int size);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int maxCount);
}
