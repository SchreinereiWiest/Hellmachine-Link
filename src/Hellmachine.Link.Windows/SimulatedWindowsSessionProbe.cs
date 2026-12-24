using Hellmachine.Link.Core.Diagnostics;

namespace Hellmachine.Link.Windows;

public sealed class SimulatedWindowsSessionProbe : IWindowsSessionProbe
{
    public ValueTask<Availability> CheckAsync(CancellationToken cancellationToken)
    {
        return cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<Availability>(cancellationToken)
            : ValueTask.FromResult(Availability.Unknown);
    }
}
