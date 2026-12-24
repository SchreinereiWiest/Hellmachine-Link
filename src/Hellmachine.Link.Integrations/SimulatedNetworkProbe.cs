using Hellmachine.Link.Core.Diagnostics;

namespace Hellmachine.Link.Integrations;

public sealed class SimulatedNetworkProbe : INetworkProbe
{
    public ValueTask<Availability> CheckAsync(CancellationToken cancellationToken)
    {
        return cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<Availability>(cancellationToken)
            : ValueTask.FromResult(Availability.Unknown);
    }
}
