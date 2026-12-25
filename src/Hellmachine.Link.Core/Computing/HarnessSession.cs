namespace Hellmachine.Link.Core.Computing;

public sealed class HarnessSession(TimeProvider time, Func<double> jitter)
{
    private HarnessConfiguration? current;
    private long credentialRevision;
    private Guid enrollmentId;
    private int failures;

    public HarnessStatus Status { get; private set; } = new(HarnessPhase.Disabled, null, null);

    public void Configure(HarnessConfiguration options, long revision)
    {
        if (current == options && credentialRevision == revision) { return; }
        current = options;
        credentialRevision = revision;
        enrollmentId = Guid.Empty;
        failures = 0;
        Status = new(options.Mode switch
        {
            HarnessMode.Disabled => HarnessPhase.Disabled,
            HarnessMode.Pending => HarnessPhase.ContractPending,
            _ => HarnessPhase.Registering,
        }, null, null);
    }

    public bool Due => current?.Mode is HarnessMode.Mock or HarnessMode.DraftTest &&
        (Status.NextAttemptUtc is null || Status.NextAttemptUtc <= time.GetUtcNow());

    public async Task<HeartbeatReply?> TickAsync(IHarnessTransport transport, Uri? endpoint,
        ReadOnlyMemory<byte> credential, NodeRegistration registration,
        Func<Guid, NodeHeartbeat> heartbeat, CancellationToken token)
    {
        if (!Due || current is null) { return null; }
        if (current.Mode == HarnessMode.DraftTest && !ComputeValidation.IsBearer(credential.Span))
        {
            Fail(HarnessPhase.CredentialMissing, TimeSpan.FromSeconds(15));
            return null;
        }

        if (enrollmentId == Guid.Empty)
        {
            var enrolled = await transport.RegisterAsync(endpoint, credential, registration, token).ConfigureAwait(false);
            if (enrolled.Value is not { } entry || entry.Version != HarnessContract.Version ||
                entry.NodeId != registration.NodeId || entry.EnrollmentId == Guid.Empty)
            {
                Fail(enrolled.Value is null ? enrolled.Phase : HarnessPhase.Incompatible, enrolled.RetryAfter);
                return null;
            }

            enrollmentId = entry.EnrollmentId;
            Status = new(HarnessPhase.Reconciling, time.GetUtcNow(), time.GetUtcNow().AddSeconds(1));
            return null;
        }

        var beat = await transport.HeartbeatAsync(endpoint, credential, heartbeat(enrollmentId), token).ConfigureAwait(false);
        if (beat.Value is not { } reply || reply.Version != HarnessContract.Version ||
            reply.NodeId != registration.NodeId || reply.EnrollmentId != enrollmentId)
        {
            Fail(beat.Value is null ? beat.Phase : HarnessPhase.Incompatible, beat.RetryAfter);
            return null;
        }

        failures = 0;
        var now = time.GetUtcNow();
        Status = new(reply.Reconciled ? HarnessPhase.Online : HarnessPhase.Reconciling,
            now, now.AddSeconds(current.HeartbeatSeconds + Math.Clamp(jitter(), 0, 1)));
        return reply;
    }

    private void Fail(HarnessPhase phase, TimeSpan? retry)
    {
        enrollmentId = Guid.Empty;
        failures = Math.Min(6, failures + 1);
        var local = Math.Min(300, 5 * (1 << failures) + Math.Clamp(jitter(), 0, 1) * 3);
        var seconds = Math.Max(local, Math.Clamp(retry?.TotalSeconds ?? 0, 0, 86400));
        Status = new(phase, Status.LastSeenUtc, time.GetUtcNow().AddSeconds(seconds));
    }
}
