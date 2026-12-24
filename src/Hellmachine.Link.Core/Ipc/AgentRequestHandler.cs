using System.Text.Json;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Core.Ipc;

public sealed class AgentRequestHandler(
    JsonSettingsStore<MachineSettings> store,
    Func<SettingsState, CancellationToken, Task<AgentStatus>> getStatus,
    DiagnosticLog log,
    Action<WorkspaceChanged>? workspaceChanged = null,
    MonitoringCache? monitoring = null)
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

        if (request.Operation == AgentProtocol.GetDiagnostics && Empty(request))
        {
            return new(AgentProtocol.Version, AgentError.None, null,
                Diagnostics: await log.ReadRecentAsync(DiagnosticComponent.Agent, cancellationToken).ConfigureAwait(false));
        }

        var existing = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        var result = request.Operation switch
        {
            AgentProtocol.GetState or AgentProtocol.GetMonitoring when Empty(request) => AgentError.None,
            AgentProtocol.UpdateSettings or AgentProtocol.UpdateMonitoring when !peer.CanWrite => AgentError.Forbidden,
            AgentProtocol.UpdateSettings when request.Workspace is null && request.Monitoring is null &&
                request.Settings is { Monitoring: null } settings && LinkSettings.IsValid(settings) =>
                await SaveAsync(existing.Value with { ComputePolicy = settings.ComputePolicy }, cancellationToken).ConfigureAwait(false),
            AgentProtocol.UpdateMonitoring when request.Workspace is null && request.Settings is null &&
                request.Monitoring is { } options && LinkSettings.IsValid(options) =>
                await SaveAsync(existing.Value with { Monitoring = options }, cancellationToken).ConfigureAwait(false),
            AgentProtocol.NotifyWorkspace when request.Settings is null && request.Monitoring is null && request.Workspace is { } change &&
                WorkspaceValidation.IsId(change.WorkspaceId) => NotifyWorkspace(change),
            _ => AgentError.InvalidRequest,
        };

        if (result != AgentError.None)
        {
            return Reject(result);
        }

        var current = request.Operation is AgentProtocol.UpdateSettings or AgentProtocol.UpdateMonitoring
            ? await store.LoadAsync(cancellationToken).ConfigureAwait(false) : existing;
        var status = await getStatus(current.State, cancellationToken).ConfigureAwait(false);
        var includesMonitoring = request.Operation is AgentProtocol.GetMonitoring or AgentProtocol.UpdateMonitoring;
        var canChange = peer.CanWrite && current.CanSave;
        return new AgentReply(AgentProtocol.Version, AgentError.None,
            new AgentState(status, current.Value with { Monitoring = null }, canChange),
            includesMonitoring ? monitoring?.Read() : null,
            includesMonitoring && canChange ? current.Value.Monitoring ?? MonitoringOptions.Defaults : null);
    }

    private static bool Empty(AgentRequest request) =>
        request.Settings is null && request.Workspace is null && request.Monitoring is null;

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
