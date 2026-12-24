namespace Hellmachine.Link.Core.Diagnostics;

public interface IWindowsSessionProbe
{
    ValueTask<Availability> CheckAsync(CancellationToken cancellationToken);
}
