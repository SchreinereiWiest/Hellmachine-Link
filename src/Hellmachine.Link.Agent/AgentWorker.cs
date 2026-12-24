using Hellmachine.Link.Core.Diagnostics;

namespace Hellmachine.Link.Agent;

internal sealed partial class AgentWorker(LocalStatusReader statusReader, ILogger<AgentWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var status = await statusReader.ReadAsync(stoppingToken);
        LogStarted(logger, status.WindowsSession, status.Network);

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        finally
        {
            LogStopped(logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Agent im Konsolenmodus gestartet. Windows-Sitzung: {WindowsSession}, Netzwerk: {Network}.")]
    private static partial void LogStarted(ILogger logger, Availability windowsSession, Availability network);

    [LoggerMessage(Level = LogLevel.Information, Message = "Agent beendet.")]
    private static partial void LogStopped(ILogger logger);
}
