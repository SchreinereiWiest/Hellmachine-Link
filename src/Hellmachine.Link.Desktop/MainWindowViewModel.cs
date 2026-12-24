using Hellmachine.Link.Core.Diagnostics;

namespace Hellmachine.Link.Desktop;

internal sealed class MainWindowViewModel(LocalStatus status)
{
    public string WindowsSession => FormatAvailability(status.WindowsSession);

    public string Network => FormatAvailability(status.Network);

    private static string FormatAvailability(Availability availability)
    {
        return availability switch
        {
            Availability.Available => "Verfügbar",
            Availability.Unavailable => "Nicht verfügbar",
            _ => "Unbekannt",
        };
    }
}
