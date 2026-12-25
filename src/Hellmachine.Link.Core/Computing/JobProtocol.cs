namespace Hellmachine.Link.Core.Computing;

public enum JobPhase { Acknowledged, Running, CancelRequested, Succeeded, Rejected, Cancelled, Interrupted, Failed }
public enum JobReject { None, InvalidOffer, Expired, Duplicate, Unreconciled, Policy, Capacity, JournalUnavailable }
public enum DirectiveKind { Offer, Cancel }

public sealed record JobOffer(int Version, Guid JobId, Guid LeaseId, ComputeService Service, JobKind Kind,
    JobResources Resources, DateTimeOffset LeaseUntilUtc, int TimeoutSeconds);
public sealed record JobCancel(Guid JobId, Guid LeaseId);
public sealed record JobDirective(DirectiveKind Kind, JobOffer? Offer, JobCancel? Cancel);
public sealed record JobReport(Guid JobId, Guid LeaseId, ComputeService Service, JobKind Kind, JobPhase Phase,
    int? Progress, DateTimeOffset UpdatedAtUtc, long ElapsedSeconds, JobReject Reason);
public sealed record JobAnswer(Guid JobId, Guid LeaseId, JobPhase? Phase, JobReject Reason);

public static class JobContract
{
    public const int Version = 1;

    public static bool Match(ComputeService service, JobKind kind) => (service, kind) switch
    {
        (ComputeService.Ollama, JobKind.Chat or JobKind.Embedding) => true,
        (ComputeService.ComfyUi, JobKind.Image) or (ComputeService.Tdarr, JobKind.Transcode) => true,
        _ => false,
    };

    public static bool IsShapeValid(JobOffer offer) => offer.Version == Version &&
        offer.JobId != Guid.Empty && offer.LeaseId != Guid.Empty && Match(offer.Service, offer.Kind) &&
        offer.Resources is { CpuPercent: >= 0 and <= 100, GpuPercent: >= 0 and <= 100, VramMiB: >= 0 and <= 262144,
            RamMiB: >= 0 and <= 1048576 } &&
        (offer.Resources.CpuPercent > 0 || offer.Resources.GpuPercent > 0) &&
        (offer.Resources.VramMiB == 0 || offer.Resources.GpuPercent > 0) &&
        offer.TimeoutSeconds is >= 2 and <= 300;

    public static bool IsActive(JobPhase phase) => phase is JobPhase.Acknowledged or JobPhase.Running or JobPhase.CancelRequested;
}
