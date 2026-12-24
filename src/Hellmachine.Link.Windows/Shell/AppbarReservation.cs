using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Hellmachine.Link.Windows.Shell;

[SupportedOSPlatform("windows")]
public sealed class AppbarReservation(nint window)
{
    private bool registered;
    private Rectangle? lastProposal;
    private Rectangle approved;

    public Rectangle? Position(Rectangle monitor, int height)
    {
        if (!registered)
        {
            var registration = CreateData();
            registration.Callback = PanelInterop.AppbarNotification;
            registered = PanelInterop.SendAppbar(0, ref registration) != 0;
            if (!registered) { return null; }
        }

        var data = CreateData();
        data.Edge = 1;
        data.Left = monitor.Left;
        data.Top = monitor.Top;
        data.Right = monitor.Right;
        data.Bottom = monitor.Top + height;
        if (PanelInterop.SendAppbar(2, ref data) == 0)
        {
            Release();
            return null;
        }
        data.Bottom = data.Top + height;
        if (data.Bounds != lastProposal)
        {
            lastProposal = data.Bounds;
            if (PanelInterop.SendAppbar(3, ref data) == 0)
            {
                Release();
                return null;
            }

            approved = data.Bounds;
        }

        return approved;
    }

    public void WindowMoved()
    {
        if (!registered) { return; }
        var data = CreateData();
        PanelInterop.SendAppbar(9, ref data);
    }

    public void ExplorerRestarted()
    {
        registered = false;
        lastProposal = null;
    }

    public void Release()
    {
        if (registered)
        {
            var data = CreateData();
            PanelInterop.SendAppbar(1, ref data);
        }

        ExplorerRestarted();
    }

    private AppbarData CreateData() => new() { Size = (uint)Marshal.SizeOf<AppbarData>(), Window = window };
}
