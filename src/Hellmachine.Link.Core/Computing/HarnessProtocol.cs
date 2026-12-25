namespace Hellmachine.Link.Core.Computing;

// An isolated draft contract. The existing AI-Harness admin/worker API does not expose these routes.
public static class HarnessContract
{
    public const int Version = 1;
    public const string RegisterPath = "link-draft/v1/register";
    public const string HeartbeatPath = "link-draft/v1/heartbeat";
}

public sealed record NodeRegistration(int Version, Guid NodeId, string AgentVersion, bool SimulatedJobs,
    IReadOnlyList<ComputeService> Services, Capacity? Capacity = null);
public sealed record RegistrationReply(int Version, Guid NodeId, Guid EnrollmentId);

public sealed record NodeHeartbeat(int Version, Guid NodeId, Guid EnrollmentId, Capacity Capacity,
    ComputeDecision Policy, PresenceState Presence, IReadOnlyList<JobReport> Jobs, JobAnswer? LastAnswer);
public sealed record HeartbeatReply(int Version, Guid NodeId, Guid EnrollmentId, bool Reconciled, JobDirective? Directive);
public sealed record HarnessResult<T>(T? Value, HarnessPhase Phase, TimeSpan? RetryAfter = null) where T : class;

public interface IHarnessTransport
{
    Task<HarnessResult<RegistrationReply>> RegisterAsync(Uri? endpoint, ReadOnlyMemory<byte> credential,
        NodeRegistration request, CancellationToken token);

    Task<HarnessResult<HeartbeatReply>> HeartbeatAsync(Uri? endpoint, ReadOnlyMemory<byte> credential,
        NodeHeartbeat request, CancellationToken token);
}

public interface IHarnessCredentials
{
    Task<byte[]?> ReadAsync(Uri endpoint, CancellationToken token);
    Task<bool> StoreAsync(Uri endpoint, byte[] credential, CancellationToken token);
}
