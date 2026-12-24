using Hellmachine.Link.Core.Contracts;

namespace Hellmachine.Link.Core.Monitoring;

public sealed class HardwareCollector(IHardwareSensors source, TimeProvider time, TimeSpan timeout)
{
    private readonly BoundedSample<CpuSample> cpu = new(source.GetCpuAsync, time, timeout);
    private readonly BoundedSample<MemorySample> memory = new(source.GetMemoryAsync, time, timeout);
    private readonly BoundedSample<IReadOnlyList<VolumeSample>> disks = new(source.GetVolumesAsync, time, timeout);
    private readonly BoundedSample<IReadOnlyList<GpuSample>> gpus = new(source.GetGpusAsync, time, timeout);
    private readonly BoundedSample<SystemSample> system = new(source.GetSystemAsync, time, timeout);

    public async Task<HardwareSnapshot> PollAsync(CancellationToken token)
    {
        var cpuTask = cpu.PollAsync(token);
        var memoryTask = memory.PollAsync(token);
        var disksTask = disks.PollAsync(token);
        var gpusTask = gpus.PollAsync(token);
        var systemTask = system.PollAsync(token);
        await Task.WhenAll(cpuTask, memoryTask, disksTask, gpusTask, systemTask).ConfigureAwait(false);

        return new(await cpuTask.ConfigureAwait(false), await memoryTask.ConfigureAwait(false),
            await disksTask.ConfigureAwait(false), await gpusTask.ConfigureAwait(false), await systemTask.ConfigureAwait(false));
    }
}

public sealed record MonitoringSnapshot(HardwareSnapshot Hardware, IReadOnlyList<TrendPoint> History, int IntervalSeconds,
    NetworkSnapshot? Network = null)
{
    public MonitoringSnapshot Expire(DateTimeOffset now, TimeSpan maxAge) => this with
    {
        Hardware = Hardware.Expire(now, maxAge),
        Network = Network is { } network ? network with
        {
            Management = ExpireLink(network.Management, now, maxAge),
            Server = ExpireLink(network.Server, now, maxAge),
        } : null,
    };

    private static InterfaceStatus ExpireLink(InterfaceStatus link, DateTimeOffset now, TimeSpan maxAge) =>
        link.Quality == ReadingState.Fresh && link.MeasuredAtUtc is { } sample && now - sample >= maxAge
            ? link with { Quality = ReadingState.Stale } : link;
}

public sealed class MonitoringCache(TimeProvider time)
{
    public const int HistoryLimit = 36;
    private readonly Queue<TrendPoint> history = new();
    private MonitoringSnapshot latest = new(HardwareSnapshot.Empty, [], 10);

    public MonitoringSnapshot Read()
    {
        var current = Volatile.Read(ref latest);
        return current.Expire(time.GetUtcNow(), TimeSpan.FromSeconds(Math.Max(15, 3 * current.IntervalSeconds)));
    }

    // One writer, immutable snapshots for IPC readers.
    public void Publish(HardwareSnapshot measured, int intervalSeconds, NetworkSnapshot? network = null)
    {
        var now = time.GetUtcNow();
        var aged = measured.Expire(now, TimeSpan.FromSeconds(Math.Max(15, 3 * intervalSeconds)));
        var summary = aged.Summary();
        var prior = latest.Hardware;
        var memory = measured.Memory.Value;
        if (history.Count >= HistoryLimit) { history.Dequeue(); }
        history.Enqueue(new(now, FreshMetric(summary.CpuPercent, prior.Cpu.MeasuredAtUtc),
            FreshMetric(summary.GpuPercent, prior.Gpus.MeasuredAtUtc),
            summary.MemoryUsedBytes.State == ReadingState.Fresh && prior.Memory.MeasuredAtUtc != measured.Memory.MeasuredAtUtc &&
            memory is { TotalBytes: > 0 }
                ? Math.Round(100.0 * memory.UsedBytes / memory.TotalBytes, 1) : null));
        Volatile.Write(ref latest, new MonitoringSnapshot(measured, history.ToArray(), intervalSeconds, network));
    }

    private static double? FreshMetric(Reading<double> reading, DateTimeOffset? previous) =>
        reading.State == ReadingState.Fresh && reading.MeasuredAtUtc != previous &&
        reading.Value is { } value ? Math.Round(value, 1) : null;
}
