using System.Net;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Core.Monitoring;

public enum LinkState { Unknown, Down, Up }
public enum ResourceKind { Tcp, Smb }
public enum ProbeState { NotChecked, Reachable, Unreachable, AccessDenied, Timeout, InvalidTarget }

public sealed record ResourceTarget(string Id, string Label, ResourceKind Kind, string Address, int? Port);
public sealed record ResourceStatus(ResourceTarget Target, ProbeState State, DateTimeOffset? CheckedAtUtc);
public sealed record InterfaceOption(string Id, string Name);
public sealed record InterfaceCounters(string Id, string Name, LinkState Link, long? LinkBitsPerSecond,
    long? ReceivedBytes, long? SentBytes, long? ReceiveErrors, long? SendErrors, IReadOnlyList<string> Addresses);
public sealed record InterfaceInventory(IReadOnlyList<InterfaceCounters> Interfaces, long Timestamp);
public sealed record InterfaceStatus(string Id, string? Name, LinkState Link, long? LinkBitsPerSecond,
    long? ReceivedBytesPerSecond, long? SentBytesPerSecond, long? ReceiveErrors, long? SendErrors,
    IReadOnlyList<string> Addresses, DateTimeOffset? MeasuredAtUtc, ReadingState Quality);

public sealed record NetworkSnapshot(IReadOnlyList<InterfaceOption> Adapters, InterfaceStatus Management,
    InterfaceStatus Server, IReadOnlyList<ResourceStatus> Resources);

public interface IResourceProbe
{
    Task<ProbeState> CheckAsync(ResourceTarget target, CancellationToken token);
}

public static class NetworkTarget
{
    public static bool IsValid(ResourceTarget? target) =>
        target is not null && Workspaces.WorkspaceValidation.IsId(target.Id) &&
        target.Label.Length is >= 1 and <= 48 && !string.IsNullOrWhiteSpace(target.Label) && !target.Label.Any(char.IsControl) &&
        target.Address.Length is >= 1 and <= 250 && !target.Address.Any(char.IsControl) &&
        target.Kind switch
        {
            ResourceKind.Tcp => target.Port is >= 1 and <= 65535 && IsHost(target.Address),
            ResourceKind.Smb => target.Port is null && TrySmbHost(target.Address, out _),
            _ => false,
        };

    public static bool TrySmbHost(string path, out string host)
    {
        host = "";
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) { return false; }
        var pieces = path[2..].Split('\\');
        if (pieces.Length != 2 || !IsHost(pieces[0]) || pieces[0].Contains(':') ||
            pieces[1].Length is < 1 or > 80 || pieces[1] is "." or ".." ||
            pieces[1].Any(c => char.IsControl(c) || c is '/' or ':' or '*' or '?' or '<' or '>' or '|' or '"'))
        {
            return false;
        }

        host = pieces[0];
        return true;
    }

    private static bool IsHost(string host) =>
        host.Length is >= 1 and <= 200 && !host.Any(char.IsWhiteSpace) &&
        Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;

    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) { address = address.MapToIPv4(); }
        if (IPAddress.IsLoopback(address)) { return true; }
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
            bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 169 && bytes[1] == 254;
    }
}

public sealed class NetworkCollector(Func<CancellationToken, Task<InterfaceInventory?>> read, TimeProvider time)
{
    private readonly BoundedSample<InterfaceInventory> inventory = new(read, time, TimeSpan.FromSeconds(2));
    private (InterfaceCounters? Counters, long Time) management;
    private (InterfaceCounters? Counters, long Time) server;
    private NetworkSnapshot? previous;
    private DateTimeOffset? previousSample;

    public async Task<NetworkSnapshot> PollAsync(MonitoringOptions options, CancellationToken token)
    {
        var current = await inventory.PollAsync(token).ConfigureAwait(false);
        var selectedManagement = options.ManagementAdapterId;
        var selectedServer = options.ServerAdapterId;
        if (previous is { } last && previousSample == current.MeasuredAtUtc &&
            last.Management.Id == selectedManagement && last.Server.Id == selectedServer)
        {
            return last;
        }

        var adapters = current.Value?.Interfaces ?? [];
        var stamp = current.Value?.Timestamp ?? 0;
        var next = new NetworkSnapshot(
            adapters.Take(24).Select(adapter => new InterfaceOption(adapter.Id, adapter.Name)).ToArray(),
            Read(selectedManagement, adapters, stamp, current.MeasuredAtUtc, ref management),
            Read(selectedServer, adapters, stamp, current.MeasuredAtUtc, ref server), []);
        previous = next;
        previousSample = current.MeasuredAtUtc;
        return next;
    }

    public static long? Rate(long? before, long? after, TimeSpan elapsed) =>
        before is >= 0 && after >= before && elapsed.TotalSeconds > 0
            ? long.CreateSaturating((after.Value - before.Value) / elapsed.TotalSeconds) : null;

    private InterfaceStatus Read(string id, IReadOnlyList<InterfaceCounters> all, long timestamp,
        DateTimeOffset? measured, ref (InterfaceCounters? Counters, long Time) last)
    {
        var current = all.FirstOrDefault(adapter => adapter.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        var old = last.Counters;
        var interval = old?.Id == current?.Id && old?.Link == LinkState.Up && current?.Link == LinkState.Up
            ? time.GetElapsedTime(last.Time, timestamp) : TimeSpan.Zero;
        last = (current, timestamp);
        if (current is null)
        {
            return new(id, null, LinkState.Unknown, null, null, null, null, null, [], measured, ReadingState.Unknown);
        }

        return new(id, current.Name, current.Link, current.LinkBitsPerSecond,
            Rate(old?.ReceivedBytes, current.ReceivedBytes, interval), Rate(old?.SentBytes, current.SentBytes, interval),
            current.ReceiveErrors, current.SendErrors, current.Addresses, measured, ReadingState.Fresh);
    }
}
