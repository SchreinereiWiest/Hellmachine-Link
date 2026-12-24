namespace Hellmachine.Link.Core.Diagnostics;

public interface INetworkProbe
{
    ValueTask<Availability> CheckAsync(CancellationToken cancellationToken);
}
