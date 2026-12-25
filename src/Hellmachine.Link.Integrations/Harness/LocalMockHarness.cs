using Hellmachine.Link.Core.Computing;

namespace Hellmachine.Link.Integrations.Harness;

public sealed class LocalMockHarness(TimeProvider time) : IHarnessTransport
{
    private readonly Lock sync = new();
    private JobDirective? next;
    private Guid enrolledNode;
    private Guid enrollment;

    public bool Offer(JobKind kind)
    {
        if (!Enum.IsDefined(kind)) { return false; }
        var service = kind switch { JobKind.Image => ComputeService.ComfyUi, JobKind.Transcode => ComputeService.Tdarr, _ => ComputeService.Ollama };
        lock (sync)
        {
            if (next is not null) { return false; }
            next = new(DirectiveKind.Offer, new(JobContract.Version, Guid.NewGuid(), Guid.NewGuid(), service, kind,
                new(5, 5, 256, 256), time.GetUtcNow().AddSeconds(180), 45), null);
            return true;
        }
    }

    public bool Cancel(JobReport job)
    {
        lock (sync)
        {
            if (next is not null || !JobContract.IsActive(job.Phase)) { return false; }
            next = new(DirectiveKind.Cancel, null, new(job.JobId, job.LeaseId));
            return true;
        }
    }

    public void Clear()
    {
        lock (sync) { next = null; }
    }

    public Task<HarnessResult<RegistrationReply>> RegisterAsync(Uri? endpoint, ReadOnlyMemory<byte> credential,
        NodeRegistration request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (sync)
        {
            enrolledNode = request.NodeId;
            enrollment = Guid.NewGuid();
            return Task.FromResult<HarnessResult<RegistrationReply>>(new(
                new(HarnessContract.Version, enrolledNode, enrollment), HarnessPhase.Online));
        }
    }

    public Task<HarnessResult<HeartbeatReply>> HeartbeatAsync(Uri? endpoint, ReadOnlyMemory<byte> credential,
        NodeHeartbeat request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (request.NodeId != enrolledNode || request.EnrollmentId != enrollment)
            {
                return Task.FromResult<HarnessResult<HeartbeatReply>>(new(null, HarnessPhase.InvalidCredentials));
            }

            var reply = new HeartbeatReply(HarnessContract.Version, enrolledNode, enrollment, true, next);
            next = null;
            return Task.FromResult<HarnessResult<HeartbeatReply>>(new(reply, HarnessPhase.Online));
        }
    }
}

public sealed class MockJobAdapter : IJobAdapter
{
    public JournalJob Advance(JournalJob job, DateTimeOffset now)
    {
        if (job.Phase == JobPhase.CancelRequested)
        {
            return job with { Phase = JobPhase.Cancelled, UpdatedAtUtc = now };
        }

        var progress = Math.Clamp((int)((now - job.FirstSeenUtc).TotalSeconds / 2) * 10, 0, 100);
        var phase = progress == 100 ? JobPhase.Succeeded : JobPhase.Running;
        return phase == job.Phase && progress == job.Progress ? job :
            job with { Phase = phase, Progress = progress, UpdatedAtUtc = now };
    }
}
