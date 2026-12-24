using Forms = System.Windows.Forms;

namespace Hellmachine.Link.Desktop.Shell;

internal static class TargetMonitor
{
    public static Forms.Screen Resolve(string device) =>
        Forms.Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName.Equals(device, StringComparison.OrdinalIgnoreCase))
        ?? Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
}
