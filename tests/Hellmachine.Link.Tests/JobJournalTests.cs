using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Integrations.Harness;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class JobJournalTests
{
    private static readonly ComputeDecision Ready = new(ComputeDisposition.Restricted, PolicyReason.WorkspaceRestricted,
        [JobKind.Chat], 20, 20, 1024, 2);
    private static readonly Capacity Capacity = new(80, 90, 8192, 16000);

    [Fact]
    public async Task PersistsAckProgressFinishRejectAndControlledCancellation()
    {
        using var directory = new TemporaryDirectory();
        var clock = new TestClock(DateTimeOffset.UnixEpoch.AddDays(1));
        var journal = new JobJournal(directory.File("jobs.json"), clock, new MockJobAdapter());
        await journal.InitializeAsync(CancellationToken.None);
        var offer = Offer(clock);

        var first = await journal.OfferAsync(offer, true, Ready, Capacity, CancellationToken.None);
        Assert.Equal(JobPhase.Acknowledged, first.Phase);
        Assert.Equal(first, await journal.OfferAsync(offer, true, Ready, Capacity, CancellationToken.None));
        Assert.Equal(JobReject.Duplicate, (await journal.OfferAsync(offer with { LeaseId = Guid.NewGuid() },
            true, Ready, Capacity, CancellationToken.None)).Reason);
        clock.Advance(10);
        await journal.AdvanceAsync(CancellationToken.None);
        Assert.Equal(50, Assert.Single(journal.Reports).Progress);
        clock.Advance(11);
        await journal.AdvanceAsync(CancellationToken.None);
        Assert.Equal(JobPhase.Succeeded, Assert.Single(journal.Reports).Phase);

        var another = Offer(clock);
        Assert.Equal(JobPhase.Acknowledged, (await journal.OfferAsync(another, true, Ready, Capacity, CancellationToken.None)).Phase);
        Assert.Equal(JobReject.InvalidOffer,
            (await journal.CancelAsync(new(another.JobId, Guid.NewGuid()), CancellationToken.None)).Reason);
        Assert.Equal(JobPhase.CancelRequested,
            (await journal.CancelAsync(new(another.JobId, another.LeaseId), CancellationToken.None)).Phase);
        await journal.AdvanceAsync(CancellationToken.None);
        Assert.Contains(journal.Reports, job => job.JobId == another.JobId && job.Phase == JobPhase.Cancelled);

        var denied = await journal.OfferAsync(Offer(clock), true, Ready with { Disposition = ComputeDisposition.Drain },
            Capacity, CancellationToken.None);
        Assert.Equal(JobReject.Policy, denied.Reason);
        Assert.Equal(JobPhase.Rejected, denied.Phase);
        Assert.Equal(JobReject.InvalidOffer, (await journal.OfferAsync(Offer(clock) with { Kind = JobKind.Transcode },
            true, Ready, Capacity, CancellationToken.None)).Reason);
    }

    [Fact]
    public async Task OfflineExpiredAndRestartedLeasesCannotStartNewOrDuplicateJobs()
    {
        using var directory = new TemporaryDirectory();
        var clock = new TestClock(DateTimeOffset.UnixEpoch.AddDays(1));
        var path = directory.File("jobs.json");
        var journal = new JobJournal(path, clock, new MockJobAdapter());
        await journal.InitializeAsync(CancellationToken.None);
        var offer = Offer(clock);
        Assert.Equal(JobReject.Unreconciled,
            (await journal.OfferAsync(offer, false, Ready, Capacity, CancellationToken.None)).Reason);
        Assert.Equal(JobReject.Expired,
            (await journal.OfferAsync(offer with { LeaseUntilUtc = clock.GetUtcNow() }, true, Ready, Capacity, CancellationToken.None)).Reason);
        await journal.OfferAsync(offer, true, Ready, Capacity, CancellationToken.None);

        var restarted = new JobJournal(path, clock, new MockJobAdapter());
        await restarted.InitializeAsync(CancellationToken.None);
        Assert.Empty(restarted.Running);
        Assert.Equal(JobPhase.Interrupted, Assert.Single(restarted.Reports).Phase);
        Assert.Equal(JobPhase.Interrupted,
            (await restarted.OfferAsync(offer, true, Ready, Capacity, CancellationToken.None)).Phase);

        await File.WriteAllTextAsync(path, "{");
        var corrupt = new JobJournal(path, clock, new MockJobAdapter());
        await corrupt.InitializeAsync(CancellationToken.None);
        Assert.Equal(JobReject.JournalUnavailable, (await corrupt.OfferAsync(Offer(clock), true, Ready, Capacity, CancellationToken.None)).Reason);
        Assert.Equal("{", await File.ReadAllTextAsync(path));
    }

    private static JobOffer Offer(TestClock clock) => new(1, Guid.NewGuid(), Guid.NewGuid(), ComputeService.Ollama,
        JobKind.Chat, new(5, 5, 250, 250), clock.GetUtcNow().AddMinutes(2), 45);
}
