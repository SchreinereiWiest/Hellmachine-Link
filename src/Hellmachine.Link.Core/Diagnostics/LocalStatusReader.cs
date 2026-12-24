namespace Hellmachine.Link.Core.Diagnostics;

public sealed class LocalStatusReader(IWindowsSessionProbe windowsSessionProbe, INetworkProbe networkProbe)
{
    public async Task<LocalStatus> ReadAsync(CancellationToken cancellationToken)
    {
        var windowsSession = await windowsSessionProbe.CheckAsync(cancellationToken).ConfigureAwait(false);
        var network = await networkProbe.CheckAsync(cancellationToken).ConfigureAwait(false);

        return new LocalStatus(windowsSession, network);
    }
}
