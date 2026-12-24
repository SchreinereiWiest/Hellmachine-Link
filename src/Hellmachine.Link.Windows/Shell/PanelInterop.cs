using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Hellmachine.Link.Windows.Shell;

[SupportedOSPlatform("windows")]
public static partial class PanelInterop
{
    public const int DisplayChanged = 0x007e;
    public const int DpiChanged = 0x02e0;
    public const int SettingsChanged = 0x001a;

    public static uint ExplorerRestarted { get; } = RegisterWindowMessage("TaskbarCreated");
    public static uint AppbarNotification { get; } = RegisterWindowMessage("Hellmachine.Link.Topbar.Appbar");

    public static int Scale(int dip, nint window)
    {
        var dpi = GetDpiForWindow(window);
        return (int)Math.Round(dip * (dpi == 0 ? 96 : dpi) / 96.0);
    }

    public static void Move(nint window, Rectangle bounds) =>
        SetWindowPos(window, -1, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010 | 0x0200);

    internal static nuint SendAppbar(uint message, ref AppbarData data) => SHAppBarMessage(message, ref data);

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string name);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("shell32.dll")]
    private static partial nuint SHAppBarMessage(uint message, ref AppbarData data);
}

[StructLayout(LayoutKind.Sequential)]
internal struct AppbarData
{
    public uint Size;
    public nint Window;
    public uint Callback;
    public uint Edge;
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
    public nint Param;

    public readonly Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
}
