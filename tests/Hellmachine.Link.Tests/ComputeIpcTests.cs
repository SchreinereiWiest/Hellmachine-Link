using System.Text;
using System.Text.Json;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class ComputeIpcTests
{
    [Fact]
    public async Task IpcBindsWorkspaceToPeerAndRejectsLegacyElevationAndCommands()
    {
        using var directory = new TemporaryDirectory();
        var runtime = new FakeRuntime();
        var store = LinkSettings.Machine(directory.File("machine.json"));
        var handler = CreateHandler(directory, store, runtime);
        using var workspace = JsonDocument.Parse("""
            {"version":1,"operation":"workspaceChanged","settings":null,
             "workspace":{"workspaceId":"office","policyId":"office"}}
            """);
        using var unauthorizedControl = JsonDocument.Parse("""
            {"version":1,"operation":"setComputeControl","settings":null,"compute":{"control":"drain"}}
            """);
        using var forbiddenCommand = JsonDocument.Parse("""
            {"version":1,"operation":"mockJob","settings":null,"compute":{"demo":"chat","command":"example-command"}}
            """);
        using var ambiguous = JsonDocument.Parse("""
            {"version":1,"operation":"mockJob","settings":null,"compute":{"demo":"chat","control":"resume"}}
            """);

        Assert.Equal(AgentError.None, (await handler.HandleAsync(workspace, new(true, false, 4), CancellationToken.None)).Error);
        Assert.Equal((new WorkspaceChanged("office", "office"), (uint?)4), runtime.Observation!.Value);
        Assert.Equal(AgentError.Forbidden, (await handler.HandleAsync(unauthorizedControl, new(true, false), CancellationToken.None)).Error);
        Assert.Equal(AgentError.InvalidRequest, (await handler.HandleAsync(forbiddenCommand, new(true, true), CancellationToken.None)).Error);
        Assert.Equal(AgentError.InvalidRequest, (await handler.HandleAsync(ambiguous, new(true, true), CancellationToken.None)).Error);
        Assert.False(File.Exists(directory.File("machine.json")));
        Assert.Equal(0, runtime.Jobs);
    }

    [Fact]
    public async Task EnrollmentTokenDoesNotEnterSettingsOrLogsAndDecodedBytesAreCleared()
    {
        using var directory = new TemporaryDirectory();
        var store = LinkSettings.Machine(directory.File("machine.json"));
        var runtime = new FakeRuntime();
        var handler = CreateHandler(directory, store, runtime);
        var config = ComputeConfiguration.Default with { Harness = new(HarnessMode.Pending, "https://harness.example.invalid", 10) };
        Assert.True(await store.TrySaveAsync(MachineSettings.Defaults with { Compute = config }, CancellationToken.None));
        var secret = "sample-testing-token-123";
        using var request = JsonDocument.Parse($$"""
            {"version":1,"operation":"storeHarnessCredential","settings":null,
             "compute":{"credential":"{{Convert.ToBase64String(Encoding.ASCII.GetBytes(secret))}}"}
            }
            """);

        Assert.Equal(AgentError.Forbidden, (await handler.HandleAsync(request, new(true, false), CancellationToken.None)).Error);
        Assert.Null(runtime.BytesSeen);
        Assert.Equal(AgentError.None, (await handler.HandleAsync(request, new(true, true), CancellationToken.None)).Error);
        Assert.All(runtime.BytesSeen!, value => Assert.Equal(0, value));
        Assert.DoesNotContain(secret, await File.ReadAllTextAsync(directory.File("machine.json")), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, await File.ReadAllTextAsync(directory.File("agent.jsonl")), StringComparison.Ordinal);
    }

    private static AgentRequestHandler CreateHandler(TemporaryDirectory directory, JsonSettingsStore<MachineSettings> store,
        FakeRuntime runtime) => new(store, (state, _) => Task.FromResult(new AgentStatus("0.6.0", AgentMode.Simulation,
        DateTimeOffset.UtcNow, new(Availability.Unknown, Availability.Unknown), TelemetrySnapshot.Unknown, state)),
        new DiagnosticLog(directory.File("agent.jsonl")), compute: runtime);

    private sealed class FakeRuntime : IComputeRuntime
    {
        public (WorkspaceChanged Change, uint? Session)? Observation { get; private set; }
        public byte[]? BytesSeen { get; private set; }
        public int Jobs { get; private set; }

        public ComputeStatus Read() => new(null, new(HarnessPhase.Disabled, null, null),
            new(ComputeDisposition.Unknown, PolicyReason.PresenceUnknown, [], 0, 0, 0, 0),
            PresenceState.Unknown, null, null, Capacity.Unknown, [], [], ComputeControl.Resume, false);

        public void ObserveWorkspace(WorkspaceChanged change, uint? sessionId) => Observation = (change, sessionId);
        public bool RequestDemo(ComputeConfiguration options, JobKind? kind, Guid? cancelJob) { Jobs++; return true; }
        public Task<bool> StoreCredentialAsync(HarnessConfiguration options, byte[] credential, CancellationToken token)
        {
            BytesSeen = credential;
            return Task.FromResult(true);
        }
    }
}
