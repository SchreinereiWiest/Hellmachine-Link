using Hellmachine.Link.Core.Contracts;

namespace Hellmachine.Link.Core.Monitoring;

internal sealed class BoundedSample<T>(Func<CancellationToken, Task<T?>> read, TimeProvider time, TimeSpan timeout)
    where T : class
{
    private Task<Sample<T>?>? pending;
    private Sample<T> latest = new(ReadingState.Unknown, null, null);

    public async Task<Sample<T>> PollAsync(CancellationToken token)
    {
        pending ??= Task.Run(() => CaptureAsync(token), CancellationToken.None);
        try
        {
            var next = await pending.WaitAsync(timeout, time, token).ConfigureAwait(false);
            pending = null;
            if (next is not null) { latest = next; }
        }
        catch (TimeoutException)
        {
            // Keep at most one in-flight operation even when a native call ignores cancellation.
        }

        return latest;
    }

    private async Task<Sample<T>?> CaptureAsync(CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        try
        {
            var reading = await read(limit.Token).ConfigureAwait(false);
            return reading is null ? null : new(ReadingState.Fresh, reading, time.GetUtcNow());
        }
        catch (Exception)
        {
            // Individual sources can fail or time out without losing the other readings.
            return null;
        }
    }
}
