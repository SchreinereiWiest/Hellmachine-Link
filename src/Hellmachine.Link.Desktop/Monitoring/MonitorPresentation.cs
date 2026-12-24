using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Monitoring;

namespace Hellmachine.Link.Desktop.Monitoring;

internal sealed record MetricCard(string Title, string Value, string Detail);
internal sealed record NetworkCard(string Title, string Link, string Traffic, string Addresses, string Detail);
internal sealed record ResourceRow(string Label, string Kind, string Service, string Desktop, string LastCheck);

internal static class MonitorPresentation
{
    public static IReadOnlyList<MetricCard> Cards(HardwareSnapshot hardware, NetworkSnapshot? network)
    {
        var cpu = hardware.Cpu;
        var memory = hardware.Memory;
        var ramPercent = memory.Value is { TotalBytes: > 0 } ram ? 100.0 * ram.UsedBytes / ram.TotalBytes : (double?)null;
        List<MetricCard> cards =
        [
            new("CPU", Percent(cpu.Value?.LoadPercent),
                $"Takt {Number(cpu.Value?.ClockMhz, "MHz")} · Temp. {Number(cpu.Value?.TemperatureC, "°C")} · {Quality(cpu.State)}"),
            new("RAM", Percent(ramPercent),
                $"{Bytes(memory.Value?.UsedBytes)} verwendet · {Bytes(memory.Value?.AvailableBytes)} frei · {Bytes(memory.Value?.TotalBytes)} gesamt · {Quality(memory.State)}"),
        ];

        var gpus = hardware.Gpus;
        if (gpus.Value is { Count: > 0 } devices)
        {
            foreach (var gpu in devices)
            {
                cards.Add(new(gpu.Name, Percent(gpu.LoadPercent),
                    $"VRAM {Bytes(gpu.UsedBytes)} / {Bytes(gpu.TotalBytes)} · {Number(gpu.TemperatureC, "°C")} · {Number(gpu.PowerWatts, "W")} · Lüfter {Percent(gpu.FanPercent)} · {Quality(gpus.State)}"));
            }
        }
        else { cards.Add(new("GPU", "—", "Keine NVIDIA-Messdaten verfügbar")); }

        if (hardware.Volumes.Value is { Count: > 0 } volumes)
        {
            cards.AddRange(volumes.Select(volume => new MetricCard($"Laufwerk {volume.Drive}", $"{Bytes(volume.FreeBytes)} frei",
                $"{Bytes(volume.TotalBytes)} gesamt · {Quality(hardware.Volumes.State)}")));
        }
        else { cards.Add(new("Storage", "—", "Keine Messdaten für feste Laufwerke")); }

        cards.Add(new("Netzwerk", network is null ? "—" : $"{Link(network.Management)} / {Link(network.Server)}",
            "Management / Servernetz"));
        return cards;
    }

    public static NetworkCard Network(string role, InterfaceStatus? adapter)
    {
        if (adapter is null || adapter.Id.Length == 0) { return new(role, "Nicht zugeordnet", "", "", ""); }
        return new(role, $"{adapter.Name ?? "Adapter nicht gefunden"} · {Link(adapter)} · {LinkSpeed(adapter.LinkBitsPerSecond)}",
            $"Empfang {Rate(adapter.ReceivedBytesPerSecond)} · Senden {Rate(adapter.SentBytesPerSecond)}",
            adapter.Addresses.Count > 0 ? string.Join(" · ", adapter.Addresses) : "Keine lokalen Adressen verfügbar",
            $"Empfangs-/Sendefehler {Number(adapter.ReceiveErrors, "")} / {Number(adapter.SendErrors, "")} · {Time(adapter.MeasuredAtUtc)} · {Quality(adapter.Quality)}");
    }

    public static IReadOnlyList<ResourceRow> Resources(NetworkSnapshot? network, IReadOnlyList<ResourceStatus> desktop, bool offline) =>
        (network?.Resources ?? []).Select(service =>
        {
            var user = desktop.FirstOrDefault(entry => entry.Target == service.Target);
            return new ResourceRow(service.Target.Label, service.Target.Kind == ResourceKind.Smb ? "SMB" : "TCP",
                Probe(service) + (offline ? " · veraltet" : ""),
                service.Target.Kind == ResourceKind.Smb ? Probe(user) : "—",
                $"Dienst {Time(service.CheckedAtUtc)} · Benutzer {Time(user?.CheckedAtUtc)}");
        }).ToArray();

    public static string Topbar(HardwareSnapshot hardware)
    {
        var ram = hardware.Memory.Value;
        var gpu = hardware.Summary().GpuPercent;
        return $"CPU {Percent(hardware.Cpu.Value?.LoadPercent)}{Stale(hardware.Cpu.State)}  " +
            $"GPU {Percent(gpu.Value)}{Stale(gpu.State)}  " +
            $"RAM {Percent(ram is { TotalBytes: > 0 } ? 100.0 * ram.UsedBytes / ram.TotalBytes : null)}{Stale(hardware.Memory.State)}";
    }

    public static string Uptime(HardwareSnapshot hardware) =>
        hardware.System.Value is { } system
            ? $"{TimeSpan.FromSeconds(system.UptimeSeconds).ToString(@"d\.hh\:mm", CultureInfo.InvariantCulture)} Tage.Std:Min · {Quality(hardware.System.State)}"
            : "Unbekannt";

    public static string Power(HardwareSnapshot hardware) => hardware.System.Value switch
    {
        { OnAcPower: true } value => $"Netzbetrieb · Akku {Percent(value.BatteryPercent)} · {Quality(hardware.System.State)}",
        { OnAcPower: false } value => $"Akkubetrieb · Akku {Percent(value.BatteryPercent)} · {Quality(hardware.System.State)}",
        _ => "Stromversorgung unbekannt",
    };

    public static Geometry Trend(IReadOnlyList<TrendPoint> history, Func<TrendPoint, double?> select)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var previous = false;
            for (var index = 0; index < history.Count; index++)
            {
                var value = select(history[index]);
                if (value is not { } number || !double.IsFinite(number)) { previous = false; continue; }

                var x = 299.0 * (index + MonitoringCache.HistoryLimit - history.Count) / (MonitoringCache.HistoryLimit - 1);
                var point = new Point(x, 43 - 42 * Math.Clamp(number, 0, 100) / 100);
                if (previous) { context.LineTo(point, true, false); }
                else { context.BeginFigure(point, false, false); }
                previous = true;
            }
        }

        geometry.Freeze();
        return geometry;
    }

    public static string Time(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture) ?? "—";

    private static string Quality(ReadingState value) => value switch
    {
        ReadingState.Fresh => "Aktuell",
        ReadingState.Stale => "Veraltet",
        _ => "Unbekannt",
    };

    private static string Stale(ReadingState value) => value == ReadingState.Stale ? " · alt" : "";

    private static string Link(InterfaceStatus adapter) => adapter.Link switch
    {
        LinkState.Up => "Verbunden" + Stale(adapter.Quality),
        LinkState.Down => "Getrennt" + Stale(adapter.Quality),
        _ => "Unbekannt",
    };

    private static string Probe(ResourceStatus? status) => status?.State switch
    {
        ProbeState.Reachable => "Erreichbar",
        ProbeState.AccessDenied => "Zugriff verweigert",
        ProbeState.Unreachable => "Nicht erreichbar",
        ProbeState.Timeout => "Zeitlimit erreicht",
        ProbeState.InvalidTarget => "Kein internes Ziel",
        _ => "Noch nicht geprüft",
    };

    private static string LinkSpeed(long? bits) => bits is { } value
        ? value >= 1_000_000_000 ? Number(value / 1e9, "Gbit/s") : Number(value / 1e6, "Mbit/s")
        : "—";
    private static string Rate(long? bytes) => bytes is null ? "—" : Bytes(bytes) + "/s";
    private static string Percent(double? value) => Number(value, "%");

    private static string Bytes(long? count) => count switch
    {
        null => "—",
        >= 1L << 40 => Number(count / (double)(1L << 40), "TiB"),
        >= 1L << 30 => Number(count / (double)(1L << 30), "GiB"),
        >= 1L << 20 => Number(count / (double)(1L << 20), "MiB"),
        >= 1L << 10 => Number(count / (double)(1L << 10), "KiB"),
        _ => Number(count, "B"),
    };

    private static string Number(double? value, string unit) =>
        value is { } number ? $"{number.ToString("0.#", CultureInfo.CurrentCulture)} {unit}".TrimEnd() : "—";
}
