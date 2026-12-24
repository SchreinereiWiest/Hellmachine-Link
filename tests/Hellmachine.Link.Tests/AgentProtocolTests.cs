using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class AgentProtocolTests
{
    [Fact]
    public async Task WorkspaceNotificationIsAdvisoryAndRequiresAnAuthenticatedPeer()
    {
        using var directory = new TemporaryDirectory();
        var store = LinkSettings.Machine(directory.File("machine.json"));
        var events = new List<WorkspaceChanged>();
        var handler = new AgentRequestHandler(store, (state, _) => Task.FromResult(SampleStatus(state)),
            new DiagnosticLog(directory.File("agent.jsonl")), events.Add);
        using var request = JsonDocument.Parse("""
            {"version":1,"operation":"workspaceChanged","settings":null,"workspace":{"workspaceId":"gaming"}}
            """);
        using var invalid = JsonDocument.Parse("""
            {"version":1,"operation":"workspaceChanged","settings":null,"workspace":{"workspaceId":"./bad"}}
            """);

        Assert.Equal(AgentError.Forbidden, (await handler.HandleAsync(request, default, CancellationToken.None)).Error);
        Assert.Equal(AgentError.InvalidRequest, (await handler.HandleAsync(invalid, new(true, false), CancellationToken.None)).Error);
        Assert.Equal(AgentError.None, (await handler.HandleAsync(request, new(true, false), CancellationToken.None)).Error);
        Assert.Equal(new WorkspaceChanged("gaming"), Assert.Single(events));
        Assert.False(File.Exists(directory.File("machine.json")));
    }

    [Fact]
    public async Task PermitsReadsButOnlyWritesForAnAuthorizedPeer()
    {
        using var directory = new TemporaryDirectory();
        var (handler, store) = CreateHandler(directory);
        using var read = JsonDocument.Parse("""{"version":1,"operation":"getState","settings":null}""");
        using var update = JsonDocument.Parse("""
            {"version":1,"operation":"updateSettings","settings":{"schemaVersion":1,"computePolicy":{"allowNewJobs":true}}}
            """);

        var anonymous = await handler.HandleAsync(read, default, CancellationToken.None);
        var readOnly = await handler.HandleAsync(read, new(true, false), CancellationToken.None);
        var denied = await handler.HandleAsync(update, new(true, false), CancellationToken.None);
        var initial = await store.LoadAsync(CancellationToken.None);
        var allowed = await handler.HandleAsync(update, new(true, true), CancellationToken.None);

        Assert.Equal(AgentError.Forbidden, anonymous.Error);
        Assert.False(readOnly.State!.CanChangeSettings);
        Assert.Equal(AgentError.Forbidden, denied.Error);
        Assert.False(initial.Value.ComputePolicy.AllowNewJobs);
        Assert.Equal(AgentError.None, allowed.Error);
        Assert.True(allowed.State!.Settings.ComputePolicy.AllowNewJobs);
        Assert.Equal(ReadingState.Unknown, allowed.State.Status.Telemetry.CpuPercent.State);
        Assert.Null(allowed.State.Status.Telemetry.CpuPercent.Value);
        Assert.True((await store.LoadAsync(CancellationToken.None)).Value.ComputePolicy.AllowNewJobs);
    }

    [Theory]
    [InlineData("""{"version":0,"unknownLegacyOperation":true}""", AgentError.UnsupportedVersion)]
    [InlineData("""{"version":1,"operation":"example-secret","settings":null}""", AgentError.InvalidRequest)]
    [InlineData("""{"version":1,"operation":"getState","settings":null,"token":"example-secret"}""", AgentError.InvalidRequest)]
    [InlineData("""{"version":1,"operation":"updateSettings","settings":{"schemaVersion":8,"computePolicy":{"allowNewJobs":true}}}""",
        AgentError.InvalidRequest)]
    public async Task RejectsInvalidMessagesAndExcludesPayloadsFromLogs(string request, AgentError expected)
    {
        using var directory = new TemporaryDirectory();
        var (handler, store) = CreateHandler(directory);
        using var document = JsonDocument.Parse(request);

        var reply = await handler.HandleAsync(document, new(true, true), CancellationToken.None);

        Assert.Equal(expected, reply.Error);
        Assert.Equal(SettingsState.Defaults, (await store.LoadAsync(CancellationToken.None)).State);
        var line = await File.ReadAllTextAsync(directory.File("agent.jsonl"));
        Assert.DoesNotContain("example-secret", line, StringComparison.Ordinal);
        using var entry = JsonDocument.Parse(line);
        Assert.Equal("RequestRejected", entry.RootElement.GetProperty("code").GetString());
        Assert.Equal(2, entry.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public async Task RollingLogKeepsOnlyTheCurrentFileAndTwoArchives()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.File("agent.jsonl");
        var log = new DiagnosticLog(path, maxBytes: 1);

        log.Write(DiagnosticEvent.AgentStarted);
        log.Write(DiagnosticEvent.SettingsSaved);
        log.Write(DiagnosticEvent.RequestRejected);
        log.Write(DiagnosticEvent.AgentStopped);

        Assert.Contains("AgentStopped", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
        Assert.Contains("RequestRejected", await File.ReadAllTextAsync(path + ".1"), StringComparison.Ordinal);
        Assert.Contains("SettingsSaved", await File.ReadAllTextAsync(path + ".2"), StringComparison.Ordinal);
        Assert.False(File.Exists(path + ".3"));
    }

    [Fact]
    public async Task RejectsAnOversizeFrameBeforeReadingItsPayload()
    {
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, PipeFrame.MaxPayloadBytes + 1);
        using var stream = new MemoryStream(header);

        await Assert.ThrowsAsync<InvalidDataException>(() => PipeFrame.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task NewRequestReconnectsAfterTimeout()
    {
        var name = $"hellmachine-test-{Guid.NewGuid():N}";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var client = new AgentPipeClient(
            () => new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous),
            _ => true,
            TimeSpan.FromMilliseconds(250));

        await using (var unresponsiveServer = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            var accepted = unresponsiveServer.WaitForConnectionAsync(deadline.Token);
            var timeout = await client.GetStateAsync(deadline.Token);
            await accepted;
            Assert.Equal(AgentError.Timeout, timeout.Error);
        }

        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var response = ReplyAsync(server, deadline.Token);

        var reply = await client.GetStateAsync(deadline.Token);

        Assert.Equal(AgentError.None, reply.Error);
        Assert.Equal("0.3.0", reply.State!.Status.Version);
        await response;
    }

    private static async Task ReplyAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        await server.WaitForConnectionAsync(cancellationToken);
        using var document = await PipeFrame.ReadAsync(server, cancellationToken);
        Assert.Equal(AgentProtocol.GetState, PipeFrame.Deserialize<AgentRequest>(document).Operation);
        var status = SampleStatus(SettingsState.Defaults);
        await PipeFrame.WriteAsync(server, new AgentReply(1, AgentError.None,
            new AgentState(status, MachineSettings.Defaults, true)), cancellationToken);
    }

    private static (AgentRequestHandler Handler, JsonSettingsStore<MachineSettings> Store) CreateHandler(TemporaryDirectory directory)
    {
        var store = LinkSettings.Machine(directory.File("machine.json"));
        var log = new DiagnosticLog(directory.File("agent.jsonl"));
        return (new(store, (state, _) => Task.FromResult(SampleStatus(state)), log), store);
    }

    private static AgentStatus SampleStatus(SettingsState state) => new(
        "0.3.0", AgentMode.Simulation, DateTimeOffset.UnixEpoch, new(Availability.Unknown, Availability.Unknown),
        TelemetrySnapshot.Unknown, state);
}
