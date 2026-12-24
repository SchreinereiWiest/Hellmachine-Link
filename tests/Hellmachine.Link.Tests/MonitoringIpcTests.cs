using System.Text;
using System.Text.Json;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class MonitoringIpcTests
{
    [Fact]
    public async Task AdminOptionsAndLegacyComputeWritesPreserveEachOthersSettings()
    {
        using var directory = new TemporaryDirectory();
        var store = LinkSettings.Machine(directory.File("machine.json"));
        var cache = new MonitoringCache(TimeProvider.System);
        var handler = new AgentRequestHandler(store, (state, _) => Task.FromResult(new AgentStatus("0.5.0",
            AgentMode.Simulation, DateTimeOffset.UtcNow, new(Availability.Unknown, Availability.Unknown),
            TelemetrySnapshot.Unknown, state)), new DiagnosticLog(directory.File("agent.jsonl")), monitoring: cache);

        using var update = JsonDocument.Parse("""
            {"version":1,"operation":"updateMonitoring","settings":null,
             "monitoring":{"intervalSeconds":15,"managementAdapterId":"test-management","serverAdapterId":"test-server"}}
            """);
        using var policy = JsonDocument.Parse("""
            {"version":1,"operation":"updateSettings","settings":{"schemaVersion":1,"computePolicy":{"allowNewJobs":true}}}
            """);
        using var read = JsonDocument.Parse("""{"version":1,"operation":"getMonitoring","settings":null}""");
        using var legacy = JsonDocument.Parse("""{"version":1,"operation":"getState","settings":null}""");

        Assert.Equal(AgentError.Forbidden, (await handler.HandleAsync(update, new(true, false), CancellationToken.None)).Error);
        Assert.Equal(15, (await handler.HandleAsync(update, new(true, true), CancellationToken.None)).EditableMonitoring!.IntervalSeconds);
        Assert.Equal(AgentError.None, (await handler.HandleAsync(policy, new(true, true), CancellationToken.None)).Error);
        Assert.Equal(15, (await store.LoadAsync(CancellationToken.None)).Value.Monitoring!.IntervalSeconds);
        var ordinary = await handler.HandleAsync(read, new(true, false), CancellationToken.None);
        Assert.NotNull(ordinary.Monitoring);
        Assert.Null(ordinary.EditableMonitoring);
        Assert.True(ordinary.State!.Settings.ComputePolicy.AllowNewJobs);
        var priorClientReply = await handler.HandleAsync(legacy, new(true, true), CancellationToken.None);
        Assert.Null(priorClientReply.Monitoring);
        Assert.Null(priorClientReply.State!.Settings.Monitoring);
    }

    [Fact]
    public async Task LogsAndExportOnlyIncludeAllowlistedFieldsAndCodes()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.File("agent.jsonl");
        await File.WriteAllTextAsync(path, """
            {"utc":"2026-01-02T03:04:05Z","code":"WorkspaceChanged","secret":"fake-secret","address":"192.0.2.1"}
            {"utc":"2026-01-02T03:04:05Z","code":"fake-secret"}
            {"utc":"2026-01-02T03:04:05Z","code":"1"}
            {"utc":
            """);

        var entries = await new DiagnosticLog(path).ReadRecentAsync(DiagnosticComponent.Agent, CancellationToken.None);
        var entry = Assert.Single(entries);
        Assert.Equal(DiagnosticEvent.WorkspaceChanged, entry.Code);
        var exported = Encoding.UTF8.GetString(DiagnosticExport.Serialize(entries));
        Assert.DoesNotContain("fake-secret", exported, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.1", exported, StringComparison.Ordinal);
        Assert.Contains("workspaceChanged", exported, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FullMonitoringFrameRemainsBounded()
    {
        var time = DateTimeOffset.UtcNow;
        var label = new string('例', 48);
        var adapters = Enumerable.Range(1, 24).Select(index => new InterfaceOption($"adapter-{index}", label)).ToArray();
        var link = new InterfaceStatus("adapter-1", label, LinkState.Up, 10_000_000_000, 1200, 3400, 1, 2, ["192.0.2.2"], time, ReadingState.Fresh);
        var targets = Enumerable.Range(1, 6).Select(index => new ResourceTarget($"share-{index}", label,
            ResourceKind.Smb, @"\\storage.example.invalid\" + new string('例', 80), null)).ToArray();
        var gpus = Enumerable.Range(1, 6).Select(index => new GpuSample(label, $"GPU-example-{index}", 1, 1, 2, 70, 32, 0)).ToArray();
        var disks = Enumerable.Range(1, 12).Select(index => new VolumeSample($"disk-{index}", 200, 190)).ToArray();
        var hardware = HardwareSnapshot.Empty with
        {
            Gpus = new(ReadingState.Fresh, gpus, time),
            Volumes = new(ReadingState.Fresh, disks, time),
        };
        var snapshot = new MonitoringSnapshot(hardware, Enumerable.Repeat(new TrendPoint(time, 3, 5, 6),
            MonitoringCache.HistoryLimit).ToArray(), 10,
            new(adapters, link, link, targets.Select(target => new ResourceStatus(target, ProbeState.Timeout, time)).ToArray()));
        var reply = new AgentReply(1, AgentError.None, null, snapshot, new(10, "adapter-1", "adapter-2", targets));

        using var stream = new MemoryStream();
        await PipeFrame.WriteAsync(stream, reply, CancellationToken.None);
        stream.Position = 0;
        using var frame = await PipeFrame.ReadAsync(stream, CancellationToken.None);
        Assert.Equal(24, PipeFrame.Deserialize<AgentReply>(frame).Monitoring!.Network!.Adapters.Count);
        Assert.Equal(ReadingState.Stale, snapshot.Expire(time, TimeSpan.Zero).Network!.Management.Quality);
    }
}
