using System.Text.Json;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Core.Ipc;

public sealed class AgentRequestHandler(
    JsonSettingsStore<MachineSettings> store,
    Func<SettingsState, CancellationToken, Task<AgentStatus>> getStatus,
    DiagnosticLog log,
    Action<WorkspaceChanged>? workspaceChanged = null)
{
    public async Task<AgentReply> HandleAsync(JsonDocument document, PeerAccess peer, CancellationToken cancellationToken)
    {
        if (!peer.CanRead)
        {
            return Reject(AgentError.Forbidden);
        }

        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var requestedVersion))
        {
            return Reject(AgentError.InvalidRequest);
        }

        if (requestedVersion != AgentProtocol.Version)
        {
            return Reject(AgentError.UnsupportedVersion);
        }

        AgentRequest request;
        try
        {
            request = PipeFrame.Deserialize<AgentRequest>(document);
        }
        catch (JsonException)
        {
            return Reject(AgentError.InvalidRequest);
        }

        var result = request.Operation switch
        {
            AgentProtocol.GetState when request.Settings is null && request.Workspace is null => AgentError.None,
            AgentProtocol.UpdateSettings when !peer.CanWrite => AgentError.Forbidden,
            AgentProtocol.UpdateSettings when request.Workspace is null && request.Settings is { } settings && LinkSettings.IsValid(settings) =>
                await SaveAsync(settings, cancellationToken).ConfigureAwait(false),
            AgentProtocol.NotifyWorkspace when request.Settings is null && request.Workspace is { } change &&
                WorkspaceValidation.IsId(change.WorkspaceId) => NotifyWorkspace(change),
            _ => AgentError.InvalidRequest,
        };

        if (result != AgentError.None)
        {
            return Reject(result);
        }

        var current = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        var status = await getStatus(current.State, cancellationToken).ConfigureAwait(false);
        return new AgentReply(AgentProtocol.Version, AgentError.None,
            new AgentState(status, current.Value, peer.CanWrite && current.CanSave));
    }

    private AgentError NotifyWorkspace(WorkspaceChanged change)
    {
        workspaceChanged?.Invoke(change);
        return AgentError.None;
    }

    private async Task<AgentError> SaveAsync(MachineSettings settings, CancellationToken cancellationToken)
    {
        var saved = await store.TrySaveAsync(settings, cancellationToken).ConfigureAwait(false);
        log.Write(saved ? DiagnosticEvent.SettingsSaved : DiagnosticEvent.SettingsSaveFailed);
        return saved ? AgentError.None : AgentError.SettingsUnavailable;
    }

    private AgentReply Reject(AgentError error)
    {
        log.Write(DiagnosticEvent.RequestRejected);
        return AgentReply.Failure(error);
    }
}
