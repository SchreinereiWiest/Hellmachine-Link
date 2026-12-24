using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Windows.Shell;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsWindowPlacement(
    Func<SessionWindow?> foreground,
    Func<string, WindowBounds?> workArea) : IWindowPlacement
{
    public PlacementWindow? FindForeground()
    {
        var window = foreground();
        return window is not null && !IsIconic(window.Handle)
            ? new PlacementWindow(window.Handle, window.ProcessId)
            : null;
    }

    public WindowBounds? GetWorkArea(string monitorId) => workArea(monitorId);

    public bool IsMaximized(PlacementWindow window) => IsZoomed(window.Handle);

    public WindowMinimum? GetMinimum(PlacementWindow window, WindowBounds workArea)
    {
        const int SizeableBorder = 0x00040000;
        if ((GetWindowLong(window.Handle, -16) & SizeableBorder) == 0) { return null; }

        var currentDpi = Math.Max(96u, GetDpiForWindow(window.Handle));
        var targetMonitor = MonitorFromPoint(new Point(workArea.X + workArea.Width / 2, workArea.Y + workArea.Height / 2), 2);
        var targetDpi = GetDpiForMonitor(targetMonitor, 0, out var dpiX, out _) == 0 ? dpiX : currentDpi;
        var data = new MinMaxInfo
        {
            MinTrackSize = new(GetSystemMetricsForDpi(34, currentDpi), GetSystemMetricsForDpi(35, currentDpi)),
        };

        // Bounded query. A window that hangs or refuses the query is left alone.
        if (SendMessageTimeout(window.Handle, 0x0024, 0, ref data, 0x22, 100, out _) == 0) { return null; }

        return new(
            (int)Math.Ceiling(data.MinTrackSize.X * (double)targetDpi / currentDpi),
            (int)Math.Ceiling(data.MinTrackSize.Y * (double)targetDpi / currentDpi));
    }

    public bool MoveIfForeground(PlacementWindow window, WindowBounds bounds)
    {
        if (FindForeground() != window || IsZoomed(window.Handle)) { return false; }
        // Keep the visual frame in the slot even when Windows adds invisible resize borders.
        if (GetWindowRect(window.Handle, out var outer) &&
            DwmGetWindowAttribute(window.Handle, 9, out var visible, (uint)Marshal.SizeOf<Rect>()) == 0)
        {
            var left = Math.Clamp(visible.Left - outer.Left, 0, 40);
            var top = Math.Clamp(visible.Top - outer.Top, 0, 40);
            var right = Math.Clamp(outer.Right - visible.Right, 0, 40);
            var bottom = Math.Clamp(outer.Bottom - visible.Bottom, 0, 40);
            bounds = new(bounds.X - left, bounds.Y - top, bounds.Width + left + right, bounds.Height + top + bottom);
        }

        return SessionWindows.Foreground == window.Handle && SetWindowPos(window.Handle, 0,
            bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x4000 | 0x0200 | 0x0010 | 0x0004);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Point(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(nint window);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static partial int GetWindowLong(nint window, int index);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Point point, uint flags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static partial nint SendMessageTimeout(nint window, uint message, nuint wParam,
        ref MinMaxInfo data, uint flags, uint timeout, out nuint result);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect bounds);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, out Rect bounds, uint size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
