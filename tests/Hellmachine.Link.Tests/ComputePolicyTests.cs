using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Core.Workspaces;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class ComputePolicyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);

    [Theory]
    [InlineData("cad", ComputeDisposition.Restricted, PolicyReason.WorkspaceRestricted)]
    [InlineData("office", ComputeDisposition.Restricted, PolicyReason.WorkspaceRestricted)]
    [InlineData("development", ComputeDisposition.Restricted, PolicyReason.WorkspaceRestricted)]
    [InlineData("gaming", ComputeDisposition.Blocked, PolicyReason.Gaming)]
    [InlineData("unmapped", ComputeDisposition.Unknown, PolicyReason.WorkspaceUnknown)]
    public void EvaluatesDefaultWorkspaces(string workspace, ComputeDisposition disposition, PolicyReason reason)
    {
        var policy = ComputePolicyEngine.Evaluate(ComputeConfiguration.Default, Input(workspace), Now);
        Assert.Equal(disposition, policy.Disposition);
        Assert.Equal(reason, policy.Reason);
        Assert.Equal(workspace is "office" or "development", policy.AllowedClasses.Contains(JobKind.Transcode));
    }

    [Fact]
    public void LockRequiresIdleAndExplicitEligibilityAndStaleJobsTakePrecedence()
    {
        var config = ComputeConfiguration.Default with { AllowUnattended = true };
        var locked = Input("office") with { Presence = new(PresenceState.Locked, 2, 60, Now) };
        Assert.Equal(PolicyReason.UnattendedNotConfirmed, ComputePolicyEngine.Evaluate(config, locked, Now).Reason);
        locked = locked with { Presence = locked.Presence with { IdleSeconds = 600 } };
        Assert.Equal(ComputeDisposition.Allow, ComputePolicyEngine.Evaluate(config, locked, Now).Disposition);
        Assert.Equal(PolicyReason.JobsUnconfirmed,
            ComputePolicyEngine.Evaluate(config, locked with { JobsReconciled = false }, Now).Reason);
        Assert.Equal(PolicyReason.PresenceUnknown, ComputePolicyEngine.Evaluate(config, locked, Now.AddSeconds(15)).Reason);
        var signedOut = locked with { Presence = new(PresenceState.SignedOut, null, null, Now), WorkspaceId = null };
        Assert.Equal(ComputeDisposition.Allow, ComputePolicyEngine.Evaluate(config, signedOut, Now).Disposition);
    }

    [Fact]
    public void OverrideCannotBypassGamingUnknownTelemetryOrPriorityApps()
    {
        var config = ComputeConfiguration.Default with { Control = ComputeControl.ForceRestricted };
        Assert.Equal(PolicyReason.Gaming, ComputePolicyEngine.Evaluate(config, Input("gaming"), Now).Reason);
        Assert.Equal(PolicyReason.TelemetryUnknown,
            ComputePolicyEngine.Evaluate(config, Input("office") with { Capacity = Capacity.Unknown }, Now).Reason);
        var active = Input("office") with { PriorityProcessActive = true, ActiveJobs = 1 };
        Assert.Equal(ComputeDisposition.Drain, ComputePolicyEngine.Evaluate(config, active, Now).Disposition);
        var allowed = ComputePolicyEngine.Evaluate(config, Input("office"), Now);
        Assert.Equal(PolicyReason.ForcedRestricted, allowed.Reason);
        Assert.Equal(1, allowed.ParallelLimit);
        Assert.Equal(PolicyReason.Maintenance,
            ComputePolicyEngine.Evaluate(config with { Control = ComputeControl.Maintenance }, Input("office"), Now).Reason);
    }

    [Fact]
    public void ChecksJobResourcesAgainstHeadroomAndLocalReserves()
    {
        var input = Input("cad");
        var decision = ComputePolicyEngine.Evaluate(ComputeConfiguration.Default, input, Now);
        var offer = new JobOffer(1, Guid.NewGuid(), Guid.NewGuid(), ComputeService.Ollama, JobKind.Chat,
            new(10, 10, 512, 512), Now.AddMinutes(2), 30);

        Assert.True(ComputePolicyEngine.Fits(decision, input.Capacity, offer, []));
        Assert.False(ComputePolicyEngine.Fits(decision, input.Capacity with { VramFreeMiB = 4096 }, offer, []));
        Assert.False(ComputePolicyEngine.Fits(decision, input.Capacity with { GpuFreePercent = null }, offer, []));
        Assert.False(ComputePolicyEngine.Fits(decision, input.Capacity, offer, [offer]));
    }

    [Fact]
    public void WorkspaceSignalsAreBoundToSessionAndExpire()
    {
        var time = new TestClock(Now);
        var workspaces = new WorkspacePresence(time);
        Assert.True(workspaces.Observe(2, new WorkspaceChanged("office", null)));
        Assert.False(workspaces.Observe(2, new WorkspaceChanged("office", null)));
        Assert.Equal("office", workspaces.Read(2)?.WorkspaceId);
        Assert.Null(workspaces.Read(3));
        Assert.Null(workspaces.Read(2, Now.AddSeconds(2)));
        time.Advance(151);
        Assert.Null(workspaces.Read(2));
    }

    private static PolicyInputs Input(string workspace) => new(true, new(PresenceState.SignedIn, 2, 5, Now),
        workspace, null, false, new(80, 85, 8192, 12000), true, true, 0);
}

internal sealed class TestClock(DateTimeOffset utc) : TimeProvider
{
    private DateTimeOffset now = utc;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(int seconds) => now = now.AddSeconds(seconds);
}
