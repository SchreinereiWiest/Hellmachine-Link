using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Windows.Monitoring;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class HardwareTests
{
    [Fact]
    public async Task HangingSensorDoesNotStartAgainOrBlockOtherSensors()
    {
        var fake = new FakeSensors();
        var collector = new HardwareCollector(fake, TimeProvider.System, TimeSpan.FromMilliseconds(70));

        var first = await collector.PollAsync(CancellationToken.None);
        var second = await collector.PollAsync(CancellationToken.None);
        fake.Gpu.SetResult([]);

        Assert.Equal(1, fake.GpuCalls);
        Assert.Equal(ReadingState.Unknown, first.Gpus.State);
        Assert.Equal(0, first.Cpu.Value!.LoadPercent);
        Assert.Equal(8, second.Memory.Value!.UsedBytes);
        Assert.Equal(ReadingState.Unknown, second.Volumes.State);
        Assert.Equal(ReadingState.Fresh, (await collector.PollAsync(CancellationToken.None)).Gpus.State);
    }

    [Fact]
    public void AgeAndHistoryKeepZeroAndMissingSeparate()
    {
        var time = new MutableTime();
        var cache = new MonitoringCache(time);
        var measured = HardwareSnapshot.Empty with
        {
            Cpu = new(ReadingState.Fresh, new(0, null, null), time.GetUtcNow()),
        };

        cache.Publish(measured, 5);
        Assert.Equal(0, Assert.Single(cache.Read().History).Cpu);
        for (var i = 0; i < MonitoringCache.HistoryLimit + 5; i++)
        {
            cache.Publish(measured, 5);
            time.Now = time.Now.AddSeconds(1);
        }

        var snapshot = cache.Read();
        Assert.Equal(MonitoringCache.HistoryLimit, snapshot.History.Count);
        Assert.All(snapshot.History, point => Assert.Null(point.Cpu));
        Assert.Null(snapshot.History[^1].Cpu);
        Assert.Equal(ReadingState.Stale, snapshot.Hardware.Cpu.State);
        Assert.Equal(0, snapshot.Hardware.Summary().CpuPercent.Value);
        Assert.Null(snapshot.Hardware.Summary().GpuPercent.Value);
    }

    [Fact]
    public void ReadsMultipleNvidiaRowsWithQuotedNamesAndUnavailableFields()
    {
        var gpus = NvidiaSmi.Parse("""
            "Test GPU, One", GPU-example-1, 0, 100, 200, [N/A], 40, 0
            Test GPU Two, GPU-example-2, 99, 1024, 16384, 180.5, 65, [Not Supported]
            """);
        Assert.Equal(2, gpus.Count);
        Assert.Equal("Test GPU, One", gpus[0].Name);
        Assert.Equal(0, gpus[0].LoadPercent);
        Assert.Null(gpus[0].PowerWatts);
        Assert.Equal(1024L * 1024 * 1024, gpus[1].UsedBytes);
        Assert.Null(gpus[1].FanPercent);
    }

    private sealed class MutableTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeSensors : IHardwareSensors
    {
        public int GpuCalls { get; private set; }
        public TaskCompletionSource<IReadOnlyList<GpuSample>?> Gpu { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<CpuSample?> GetCpuAsync(CancellationToken token) => Task.FromResult<CpuSample?>(new(0, null, null));
        public Task<MemorySample?> GetMemoryAsync(CancellationToken token) => Task.FromResult<MemorySample?>(new(10, 2));
        public Task<IReadOnlyList<VolumeSample>?> GetVolumesAsync(CancellationToken token) => throw new IOException();
        public Task<IReadOnlyList<GpuSample>?> GetGpusAsync(CancellationToken token) { GpuCalls++; return Gpu.Task; }
        public Task<SystemSample?> GetSystemAsync(CancellationToken token) => Task.FromResult<SystemSample?>(null);
    }
}
