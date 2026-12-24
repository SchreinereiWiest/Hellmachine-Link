namespace Hellmachine.Link.Core.Settings;

public static class LinkPaths
{
    public const string ServiceName = "HellmachineLinkAgent";
    public const string ProductDirectory = "Hellmachine Link";

    public static string MaintenanceFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ProductDirectory, "maintenance.lock");

    public static string AgentData(bool installed) => installed
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductDirectory, "Agent")
        : Path.Combine(DesktopData(installed: false), "Agent");

    public static string DesktopData(bool installed)
    {
        var userDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(userDirectory))
        {
            userDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }

        return Path.Combine(userDirectory, ProductDirectory, installed ? "Desktop" : "Development");
    }
}
