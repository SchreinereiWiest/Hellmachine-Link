using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class NetworkTests
{
    [Fact]
    public async Task MapsRolesAndResetsTrafficAfterLossAndAdapterReplacement()
    {
        var clock = new TestTime();
        IReadOnlyList<InterfaceCounters> inputs = [Adapter("first", 10), Adapter("second", 20)];
        var reader = new NetworkCollector(_ => Task.FromResult<InterfaceInventory?>(new(inputs, clock.GetTimestamp())), clock);
        var options = new MonitoringOptions(10, "first", "second");
        var first = await reader.PollAsync(options, CancellationToken.None);
        Assert.Null(first.Management.ReceivedBytesPerSecond);
        Assert.Equal(10_000_000_000, first.Server.LinkBitsPerSecond);

        clock.Advance(10);
        inputs = [Adapter("first", 50), Adapter("second", 20)];
        var next = await reader.PollAsync(options, CancellationToken.None);
        Assert.Equal(4, next.Management.ReceivedBytesPerSecond);
        Assert.Equal(0, next.Server.ReceivedBytesPerSecond);

        clock.Advance(10);
        inputs = [Adapter("second", 100), Adapter("third", 500)];
        var missing = await reader.PollAsync(options, CancellationToken.None);
        Assert.Equal(LinkState.Unknown, missing.Management.Link);
        Assert.Null(missing.Management.LinkBitsPerSecond);
        Assert.Null(missing.Management.ReceivedBytesPerSecond);

        clock.Advance(10);
        var replacement = await reader.PollAsync(options with { ManagementAdapterId = "third" }, CancellationToken.None);
        Assert.Null(replacement.Management.ReceivedBytesPerSecond);
        Assert.False(LinkSettings.IsValid(options with { ServerAdapterId = "first" }));
        Assert.Null(NetworkCollector.Rate(100, 1, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task BacksOffFailuresAndLeavesIndependentContextsSeparate()
    {
        var clock = new TestTime();
        var serviceProbe = new FakeProbe(ProbeState.AccessDenied);
        var desktopProbe = new FakeProbe(ProbeState.Reachable);
        var service = new ResourceChecks(serviceProbe, clock, TimeSpan.FromSeconds(1));
        var desktop = new ResourceChecks(desktopProbe, clock, TimeSpan.FromSeconds(1));
        ResourceTarget[] targets = [new("share", "Beispiel", ResourceKind.Smb, @"\\storage.example.invalid\test", null)];

        Assert.Equal(ProbeState.AccessDenied, Assert.Single(await service.PollAsync(targets, CancellationToken.None)).State);
        Assert.Equal(ProbeState.Reachable, Assert.Single(await desktop.PollAsync(targets, CancellationToken.None)).State);
        clock.Advance(10);
        await service.PollAsync(targets, CancellationToken.None);
        Assert.Equal(1, serviceProbe.Count);
        clock.Advance(12);
        await service.PollAsync(targets, CancellationToken.None);
        Assert.Equal(2, serviceProbe.Count);
    }

    [Fact]
    public async Task TimesOutWithoutStartingDuplicateBlockedChecks()
    {
        var probe = new BlockedProbe();
        var checks = new ResourceChecks(probe, TimeProvider.System, TimeSpan.FromMilliseconds(60));
        ResourceTarget[] targets = [new("share", "Beispiel", ResourceKind.Smb, @"\\storage.example.invalid\test", null)];
        var result = await checks.PollAsync(targets, CancellationToken.None);
        Assert.Equal(ProbeState.Timeout, Assert.Single(result).State);
        Assert.Equal(ProbeState.Timeout, Assert.Single(await checks.PollAsync(targets, CancellationToken.None)).State);
        Assert.Equal(1, probe.Count);
        probe.Pending.SetResult(ProbeState.Reachable);
    }

    [Theory]
    [InlineData(@"\\storage.example.invalid\test", true)]
    [InlineData(@"\\storage.example.invalid\test\file.txt", false)]
    [InlineData(@"\\?\UNC\storage.example.invalid\test", false)]
    [InlineData(@"\\storage.example.invalid\..", false)]
    public void SmbChecksOnlyAcceptAnExplicitShareRoot(string path, bool valid)
    {
        Assert.Equal(valid, NetworkTarget.IsValid(new("share", "Beispiel", ResourceKind.Smb, path, null)));
    }

    private static InterfaceCounters Adapter(string id, long counter) =>
        new(id, id, LinkState.Up, 10_000_000_000, counter, counter, null, null, []);

    private sealed class TestTime : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;
        public override long GetTimestamp() => now.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
    }

    private sealed class FakeProbe(ProbeState result) : IResourceProbe
    {
        public int Count { get; private set; }
        public Task<ProbeState> CheckAsync(ResourceTarget target, CancellationToken token)
        {
            Count++;
            return Task.FromResult(result);
        }
    }

    private sealed class BlockedProbe : IResourceProbe
    {
        public int Count { get; private set; }
        public TaskCompletionSource<ProbeState> Pending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ProbeState> CheckAsync(ResourceTarget target, CancellationToken token)
        {
            Count++;
            return Pending.Task;
        }
    }
}
