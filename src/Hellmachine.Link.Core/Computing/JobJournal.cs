using System.Text.Json;
using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Core.Computing;

public sealed record JournalJob(JobOffer Offer, JobPhase Phase, int Progress, DateTimeOffset FirstSeenUtc,
    DateTimeOffset UpdatedAtUtc, JobReject Reason)
{
    public JobReport Report() => new(Offer.JobId, Offer.LeaseId, Offer.Service, Offer.Kind, Phase,
        Phase == JobPhase.Rejected ? null : Progress, UpdatedAtUtc,
        Math.Max(0, (long)(UpdatedAtUtc - FirstSeenUtc).TotalSeconds), Reason);
}

public interface IJobAdapter
{
    JournalJob Advance(JournalJob job, DateTimeOffset now);
}

// Single writer in the agent worker. In-memory state becomes visible only after the atomic journal write.
public sealed class JobJournal(string path, TimeProvider time, IJobAdapter adapter)
{
    private const int Keep = 128;
    private const int MaxBytes = 96 * 1024;
    private IReadOnlyList<JournalJob> jobs = [];
    public bool Healthy { get; private set; }

    public IReadOnlyList<JobReport> Reports => jobs.OrderByDescending(job => JobContract.IsActive(job.Phase))
        .ThenByDescending(job => job.UpdatedAtUtc).Take(20).Select(job => job.Report()).ToArray();

    public IReadOnlyList<JobOffer> Running => jobs.Where(job => JobContract.IsActive(job.Phase)).Select(job => job.Offer).ToArray();

    public async Task InitializeAsync(CancellationToken token)
    {
        try
        {
            var bytes = await AtomicFile.ReadAsync(path, MaxBytes, token).ConfigureAwait(false);
            var file = JsonSerializer.Deserialize<DiskJournal>(bytes, LinkJson.Options);
            if (file is not { Version: JobContract.Version } || file.Jobs.Count > Keep ||
                file.Jobs.Any(job => job is null || !JobContract.IsShapeValid(job.Offer) || job.Progress is < 0 or > 100) ||
                file.Jobs.Select(job => job.Offer.JobId).Distinct().Count() != file.Jobs.Count)
            {
                return;
            }

            jobs = file.Jobs;
            Healthy = true;
            if (jobs.Any(job => JobContract.IsActive(job.Phase)))
            {
                var now = time.GetUtcNow();
                await SaveAsync(jobs.Select(job => JobContract.IsActive(job.Phase)
                    ? job with { Phase = JobPhase.Interrupted, UpdatedAtUtc = now } : job).ToArray(), token).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            Healthy = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Healthy = false;
        }
    }

    public async Task<JobAnswer> OfferAsync(JobOffer offer, bool reconciled, ComputeDecision policy, Capacity capacity,
        CancellationToken token)
    {
        JobAnswer Reject(JobReject reason) => new(offer.JobId, offer.LeaseId, JobPhase.Rejected, reason);

        if (!JobContract.IsShapeValid(offer)) { return Reject(JobReject.InvalidOffer); }
        var now = time.GetUtcNow();
        if (!Healthy) { return Reject(JobReject.JournalUnavailable); }
        var existing = jobs.FirstOrDefault(job => job.Offer.JobId == offer.JobId);
        if (existing is not null)
        {
            return existing.Offer == offer ? Answer(existing) : Reject(JobReject.Duplicate);
        }

        if (offer.LeaseUntilUtc <= now || offer.LeaseUntilUtc > now.AddMinutes(5) ||
            offer.LeaseUntilUtc - now < TimeSpan.FromSeconds(offer.TimeoutSeconds))
        {
            return Reject(JobReject.Expired);
        }

        if (!reconciled) { return Reject(JobReject.Unreconciled); }
        var retained = jobs.Where(job => JobContract.IsActive(job.Phase) || now - job.FirstSeenUtc < TimeSpan.FromDays(1)).ToArray();
        if (retained.Length >= Keep) { return Reject(JobReject.JournalUnavailable); }

        var reason = !policy.PermitsOffers || !policy.AllowedClasses.Contains(offer.Kind) ? JobReject.Policy :
            !ComputePolicyEngine.Fits(policy, capacity, offer, Running) ? JobReject.Capacity : JobReject.None;
        var next = new JournalJob(offer, reason == JobReject.None ? JobPhase.Acknowledged : JobPhase.Rejected,
            0, now, now, reason);
        return await SaveAsync([.. retained, next], token).ConfigureAwait(false)
            ? Answer(next) : Reject(JobReject.JournalUnavailable);
    }

    public async Task<JobAnswer> CancelAsync(JobCancel cancel, CancellationToken token)
    {
        var job = jobs.FirstOrDefault(entry => entry.Offer.JobId == cancel.JobId && entry.Offer.LeaseId == cancel.LeaseId);
        if (job is null) { return new(cancel.JobId, cancel.LeaseId, null, JobReject.InvalidOffer); }
        if (!Healthy) { return new(cancel.JobId, cancel.LeaseId, null, JobReject.JournalUnavailable); }
        if (!JobContract.IsActive(job.Phase) || job.Phase == JobPhase.CancelRequested) { return Answer(job); }

        var next = job with { Phase = JobPhase.CancelRequested, UpdatedAtUtc = time.GetUtcNow() };
        return await SaveAsync(jobs.Select(entry => entry == job ? next : entry).ToArray(), token).ConfigureAwait(false)
            ? Answer(next) : new(cancel.JobId, cancel.LeaseId, null, JobReject.JournalUnavailable);
    }

    public Task AdvanceAsync(CancellationToken token)
    {
        if (!Healthy || !jobs.Any(job => JobContract.IsActive(job.Phase))) { return Task.CompletedTask; }
        var now = time.GetUtcNow();
        var next = jobs.Select(job => JobContract.IsActive(job.Phase) ? Advance(job, now) : job).ToArray();
        return jobs.SequenceEqual(next) ? Task.CompletedTask : SaveAsync(next, token);
    }

    private JournalJob Advance(JournalJob job, DateTimeOffset now)
    {
        if (job.Phase != JobPhase.CancelRequested &&
            (job.Offer.LeaseUntilUtc <= now || now - job.FirstSeenUtc >= TimeSpan.FromSeconds(job.Offer.TimeoutSeconds)))
        {
            return job with { Phase = JobPhase.Interrupted, UpdatedAtUtc = now, Reason = JobReject.Expired };
        }

        return adapter.Advance(job, now);
    }

    private async Task<bool> SaveAsync(IReadOnlyList<JournalJob> next, CancellationToken token)
    {
        try
        {
            var content = JsonSerializer.SerializeToUtf8Bytes(new DiskJournal(JobContract.Version, next), LinkJson.Options);
            if (content.Length > MaxBytes) { Healthy = false; return false; }
            await AtomicFile.WriteAsync(path, content, token).ConfigureAwait(false);
            jobs = next;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Healthy = false;
            return false;
        }
    }

    private static JobAnswer Answer(JournalJob job) =>
        new(job.Offer.JobId, job.Offer.LeaseId, job.Phase, job.Reason);

    private sealed record DiskJournal(int Version, IReadOnlyList<JournalJob> Jobs);
}
