using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Integrations;
using Hellmachine.Link.Windows;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class LocalStatusReaderTests
{
    [Fact]
    public async Task SimulatedProbesReportUnknown()
    {
        var reader = new LocalStatusReader(new SimulatedWindowsSessionProbe(), new SimulatedNetworkProbe());

        var status = await reader.ReadAsync(CancellationToken.None);

        Assert.Equal(new LocalStatus(Availability.Unknown, Availability.Unknown), status);
    }

    [Fact]
    public async Task ProbeResultsStayIndependent()
    {
        var reader = new LocalStatusReader(new AvailableWindowsSession(), new SimulatedNetworkProbe());

        var status = await reader.ReadAsync(CancellationToken.None);

        Assert.Equal(new LocalStatus(Availability.Available, Availability.Unknown), status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadAsyncHonorsCancellation(bool useSimulatedSessionProbe)
    {
        using var cancellation = new CancellationTokenSource();
        IWindowsSessionProbe session = useSimulatedSessionProbe
            ? new SimulatedWindowsSessionProbe()
            : new AvailableWindowsSession();
        var reader = new LocalStatusReader(session, new SimulatedNetworkProbe());
        await cancellation.CancelAsync();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadAsync(cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    private sealed class AvailableWindowsSession : IWindowsSessionProbe
    {
        public ValueTask<Availability> CheckAsync(CancellationToken cancellationToken)
        {
            return ValueTask.FromResult(Availability.Available);
        }
    }
}
