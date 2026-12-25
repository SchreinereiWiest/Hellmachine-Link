using System.IO.Pipes;
using System.Text.Json;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Core.Ipc;

public sealed class AgentPipeClient(
    Func<NamedPipeClientStream> createPipe,
    Func<NamedPipeClientStream, bool> isTrustedServer,
    TimeSpan timeout)
{
    public Task<AgentReply> GetStateAsync(CancellationToken cancellationToken) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.GetState, null), cancellationToken);

    public Task<AgentReply> UpdateSettingsAsync(MachineSettings settings, CancellationToken cancellationToken) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.UpdateSettings, settings), cancellationToken);

    public Task<AgentReply> NotifyWorkspaceAsync(WorkspaceChanged change, CancellationToken cancellationToken) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.NotifyWorkspace, null, change), cancellationToken);

    public Task<AgentReply> GetMonitoringAsync(CancellationToken cancellationToken) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.GetMonitoring, null), cancellationToken);

    public Task<AgentReply> UpdateMonitoringAsync(MonitoringOptions next, CancellationToken cancellationToken) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.UpdateMonitoring, null, Monitoring: next), cancellationToken);

    public Task<AgentReply> GetDiagnosticsAsync(CancellationToken cancellationToken) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.GetDiagnostics, null), cancellationToken);

    public Task<AgentReply> GetNodeAsync(CancellationToken token) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.GetNode, null), token);

    public Task<AgentReply> UpdateComputeAsync(ComputeConfiguration settings, CancellationToken token) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.UpdateCompute, null, Compute: new(Configuration: settings)), token);

    public Task<AgentReply> SetComputeControlAsync(ComputeControl control, CancellationToken token) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.SetComputeControl, null, Compute: new(Control: control)), token);

    public Task<AgentReply> StoreHarnessCredentialAsync(byte[] credential, CancellationToken token) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.StoreHarnessCredential, null, Compute: new(Credential: credential)), token);

    public Task<AgentReply> RequestDemoAsync(JobKind? kind, Guid? cancel, CancellationToken token) =>
        SendAsync(new(AgentProtocol.Version, AgentProtocol.MockJob, null, Compute: new(Demo: kind, CancelJob: cancel)), token);

    private async Task<AgentReply> SendAsync(AgentRequest request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);

        try
        {
            await using var pipe = createPipe();
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            if (!isTrustedServer(pipe))
            {
                return AgentReply.Failure(AgentError.Forbidden);
            }

            await PipeFrame.WriteAsync(pipe, request, deadline.Token).ConfigureAwait(false);
            using var document = await PipeFrame.ReadAsync(pipe, deadline.Token).ConfigureAwait(false);
            var reply = PipeFrame.Deserialize<AgentReply>(document);
            if (reply.Version != AgentProtocol.Version)
            {
                return AgentReply.Failure(AgentError.UnsupportedVersion);
            }

            return reply;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AgentReply.Failure(AgentError.Timeout);
        }
        catch (UnauthorizedAccessException)
        {
            return AgentReply.Failure(AgentError.Forbidden);
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            return AgentReply.Failure(AgentError.Unavailable);
        }
    }
}
