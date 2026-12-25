using System.IO.Pipes;
using System.Text.Json;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Windows.Ipc;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace Hellmachine.Link.Agent;

internal sealed record AgentRuntime(string Version, AgentMode Mode);

internal sealed class AgentWorker(
    AgentRuntime runtime,
    LocalStatusReader statusReader,
    JsonSettingsStore<MachineSettings> settings,
    LinkPipeEndpoint endpoint,
    DiagnosticLog log,
    MonitoringCache monitoring,
    IComputeRuntime compute,
    IHostApplicationLifetime application,
    IHostLifetime hostLifetime)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = DateTimeOffset.UtcNow;
        try
        {
            var initialSettings = await settings.LoadAsync(stoppingToken);
            if (initialSettings.State == SettingsState.Migrated)
            {
                log.Write(DiagnosticEvent.SettingsMigrated);
            }
            else if (!initialSettings.CanSave)
            {
                log.Write(DiagnosticEvent.SettingsInvalid);
            }

            var handler = new AgentRequestHandler(settings, async (state, token) =>
                new AgentStatus(runtime.Version, runtime.Mode, started,
                    await statusReader.ReadAsync(token), monitoring.Read().Hardware.Summary(), state), log,
                monitoring: monitoring, compute: compute);

            await using var server = endpoint.Listen();
            log.Write(DiagnosticEvent.AgentStarted);

            while (!stoppingToken.IsCancellationRequested)
            {
                await server.WaitForConnectionAsync(stoppingToken);
                try
                {
                    await ReplyAsync(server, handler, stoppingToken);
                }
                finally
                {
                    server.Disconnect();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on Ctrl+C or a stop request from Windows.
        }
        catch (Exception)
        {
            log.Write(DiagnosticEvent.AgentFailed);
            Environment.ExitCode = 1;
            if (OperatingSystem.IsWindows() && hostLifetime is WindowsServiceLifetime service)
            {
                service.ExitCode = 1;
            }

            application.StopApplication();
        }
        finally
        {
            log.Write(DiagnosticEvent.AgentStopped);
        }
    }

    private async Task ReplyAsync(NamedPipeServerStream server, AgentRequestHandler handler, CancellationToken stoppingToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));

        try
        {
            AgentReply reply;
            try
            {
                using var document = await PipeFrame.ReadAsync(server, deadline.Token);
                reply = await handler.HandleAsync(document, endpoint.IdentifyClient(server), deadline.Token);
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException)
            {
                log.Write(DiagnosticEvent.RequestRejected);
                reply = AgentReply.Failure(AgentError.InvalidRequest);
            }

            await PipeFrame.WriteAsync(server, reply, deadline.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            log.Write(DiagnosticEvent.RequestRejected);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The client left or could not read the reply. The service keeps listening.
        }
    }
}
