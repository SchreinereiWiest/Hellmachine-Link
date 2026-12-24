using System.Net.NetworkInformation;
using Hellmachine.Link.Core.Monitoring;

namespace Hellmachine.Link.Windows.Monitoring;

public static class WindowsNetwork
{
    public static Task<InterfaceInventory?> ReadAsync(CancellationToken token)
    {
        List<InterfaceCounters> observed = [];
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            token.ThrowIfCancellationRequested();
            if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback || adapter.Id.Length > 100) { continue; }
            try { observed.Add(Read(adapter)); }
            catch (Exception exception) when (exception is NetworkInformationException or NotSupportedException)
            {
                observed.Add(new(adapter.Id, adapter.Id, LinkState.Unknown, null, null, null, null, null, []));
            }
            if (observed.Count == 32) { break; }
        }

        return Task.FromResult<InterfaceInventory?>(new(observed, TimeProvider.System.GetTimestamp()));
    }

    private static InterfaceCounters Read(NetworkInterface adapter)
    {
        var name = new string(adapter.Name.Where(character => !char.IsControl(character)).Take(48).ToArray());
        var link = adapter.OperationalStatus switch
        {
            OperationalStatus.Up => LinkState.Up,
            OperationalStatus.Down or OperationalStatus.LowerLayerDown or OperationalStatus.NotPresent => LinkState.Down,
            _ => LinkState.Unknown,
        };
        long? speed = null;
        if (link == LinkState.Up)
        {
            try { speed = adapter.Speed is > 0 and var value ? value : null; }
            catch (Exception exception) when (exception is NetworkInformationException or NotSupportedException) { }
        }

        IPInterfaceStatistics? stats = null;
        try { if (link == LinkState.Up) { stats = adapter.GetIPStatistics(); } }
        catch (Exception exception) when (exception is NetworkInformationException or NotSupportedException) { }

        string[] addresses = [];
        try { addresses = adapter.GetIPProperties().UnicastAddresses.Select(ip => ip.Address.ToString()).Take(4).ToArray(); }
        catch (Exception exception) when (exception is NetworkInformationException or NotSupportedException) { }

        return new(adapter.Id, name, link, speed, Counter(stats?.BytesReceived), Counter(stats?.BytesSent),
            Counter(stats?.IncomingPacketsWithErrors), Counter(stats?.OutgoingPacketsWithErrors), addresses);
    }

    private static long? Counter(long? value) => value >= 0 ? value : null;
}
