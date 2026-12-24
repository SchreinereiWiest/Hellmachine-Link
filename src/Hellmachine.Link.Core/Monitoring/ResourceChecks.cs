namespace Hellmachine.Link.Core.Monitoring;

public sealed class ResourceChecks(IResourceProbe probe, TimeProvider time, TimeSpan timeout)
{
    private readonly Dictionary<ResourceTarget, Check> entries = new();
    private int inFlight;

    public async Task<IReadOnlyList<ResourceStatus>> PollAsync(IReadOnlyList<ResourceTarget> targets, CancellationToken token)
    {
        foreach (var removed in entries.Keys.Except(targets).ToArray()) { entries.Remove(removed); }
        var checks = targets.Select(target => PollOneAsync(target, token)).ToArray();
        return await Task.WhenAll(checks).ConfigureAwait(false);
    }

    private async Task<ResourceStatus> PollOneAsync(ResourceTarget target, CancellationToken token)
    {
        if (!entries.TryGetValue(target, out var check))
        {
            check = new Check { Status = new(target, ProbeState.NotChecked, null) };
            entries[target] = check;
        }

        if (check.TimedOut)
        {
            if (check.Pending is { IsCompleted: false }) { return check.Status; }
            check.Pending = null;
            check.TimedOut = false;
        }

        if (check.Pending is null && time.GetUtcNow() >= check.Next && NetworkTarget.IsValid(target))
        {
            if (Interlocked.Increment(ref inFlight) <= 6)
            {
                check.Pending = Task.Run(() => CaptureAsync(target, token), CancellationToken.None);
            }
            else { Interlocked.Decrement(ref inFlight); }
        }

        if (check.Pending is null) { return check.Status; }

        ProbeState result;
        try
        {
            result = await check.Pending.WaitAsync(timeout, time, token).ConfigureAwait(false);
            check.Pending = null;
        }
        catch (TimeoutException)
        {
            check.TimedOut = true;
            result = ProbeState.Timeout;
        }

        var now = time.GetUtcNow();
        check.Failures = result == ProbeState.Reachable ? 0 : Math.Min(4, check.Failures + 1);
        check.Next = now.AddSeconds(Math.Min(120, 10 * (1 << check.Failures)));
        check.Status = new(target, result, now);
        return check.Status;
    }

    private async Task<ProbeState> CaptureAsync(ResourceTarget target, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        try { return await probe.CheckAsync(target, limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return ProbeState.Timeout; }
        catch (Exception) { return ProbeState.Unreachable; }
        finally { Interlocked.Decrement(ref inFlight); }
    }

    private sealed class Check
    {
        public required ResourceStatus Status { get; set; }
        public Task<ProbeState>? Pending { get; set; }
        public bool TimedOut { get; set; }
        public int Failures { get; set; }
        public DateTimeOffset Next { get; set; }
    }
}
