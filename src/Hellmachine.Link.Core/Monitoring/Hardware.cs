using Hellmachine.Link.Core.Contracts;
using System.Text.Json.Serialization;

namespace Hellmachine.Link.Core.Monitoring;

public sealed record Sample<T>(ReadingState State, T? Value, DateTimeOffset? MeasuredAtUtc) where T : class
{
    public Sample<T> Expire(DateTimeOffset now, TimeSpan maxAge) =>
        MeasuredAtUtc is { } measured && now - measured >= maxAge ? this with { State = ReadingState.Stale } : this;

    public Reading<TValue> Metric<TValue>(Func<T, TValue?> read) where TValue : struct =>
        Value is not null && read(Value) is { } value ? new(State, value, MeasuredAtUtc) : new(ReadingState.Unknown, null, null);
}

public sealed record CpuSample(double? LoadPercent, int? ClockMhz, double? TemperatureC);
public sealed record MemorySample(long TotalBytes, long AvailableBytes)
{
    [JsonIgnore]
    public long UsedBytes => TotalBytes - AvailableBytes;
}
public sealed record VolumeSample(string Drive, long? TotalBytes, long? FreeBytes);
public sealed record GpuSample(string Name, string? Uuid, double? LoadPercent, long? UsedBytes,
    long? TotalBytes, double? PowerWatts, double? TemperatureC, double? FanPercent);
public sealed record SystemSample(long UptimeSeconds, bool? OnAcPower, int? BatteryPercent);

public sealed record HardwareSnapshot(
    Sample<CpuSample> Cpu, Sample<MemorySample> Memory, Sample<IReadOnlyList<VolumeSample>> Volumes,
    Sample<IReadOnlyList<GpuSample>> Gpus, Sample<SystemSample> System)
{
    public static HardwareSnapshot Empty { get; } = new(
        new(ReadingState.Unknown, null, null), new(ReadingState.Unknown, null, null), new(ReadingState.Unknown, null, null),
        new(ReadingState.Unknown, null, null), new(ReadingState.Unknown, null, null));

    public HardwareSnapshot Expire(DateTimeOffset now, TimeSpan maxAge) =>
        new(Cpu.Expire(now, maxAge), Memory.Expire(now, maxAge), Volumes.Expire(now, maxAge),
            Gpus.Expire(now, maxAge), System.Expire(now, maxAge));

    public TelemetrySnapshot Summary() => new(
        Cpu.Metric<double>(cpu => cpu.LoadPercent),
        Gpus.Metric<double>(gpus => gpus.Select(gpu => gpu.LoadPercent).Max()),
        Memory.Metric<long>(memory => memory.UsedBytes),
        Volumes.Metric<long>(StorageFree));

    private static long? StorageFree(IReadOnlyList<VolumeSample> volumes)
    {
        if (volumes.Count == 0) { return null; }
        long bytes = 0;
        foreach (var volume in volumes)
        {
            if (volume.FreeBytes is not >= 0 || volume.FreeBytes > long.MaxValue - bytes) { return null; }
            bytes += volume.FreeBytes.Value;
        }

        return bytes;
    }
}

public sealed record TrendPoint(DateTimeOffset Utc, double? Cpu, double? Gpu, double? Memory);

public interface IHardwareSensors
{
    Task<CpuSample?> GetCpuAsync(CancellationToken token);
    Task<MemorySample?> GetMemoryAsync(CancellationToken token);
    Task<IReadOnlyList<VolumeSample>?> GetVolumesAsync(CancellationToken token);
    Task<IReadOnlyList<GpuSample>?> GetGpusAsync(CancellationToken token);
    Task<SystemSample?> GetSystemAsync(CancellationToken token);
}
