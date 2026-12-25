using System.Security.Cryptography;
using System.Text.Json;
using Hellmachine.Link.Core.Computing;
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
    MonitoringCache? monitoring = null,
    IComputeRuntime? compute = null)
{
    public async Task<AgentReply> HandleAsync(JsonDocument document, PeerAccess peer, CancellationToken token)
    {
        if (!peer.CanRead) { return Reject(AgentError.Forbidden); }
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var requestedVersion))
        {
            return Reject(AgentError.InvalidRequest);
        }

        if (requestedVersion != AgentProtocol.Version) { return Reject(AgentError.UnsupportedVersion); }

        AgentRequest request;
        try { request = PipeFrame.Deserialize<AgentRequest>(document); }
        catch (JsonException) { return Reject(AgentError.InvalidRequest); }

        try { return await DispatchAsync(request, peer, token).ConfigureAwait(false); }
        finally
        {
            if (request.Compute?.Credential is { } secret) { CryptographicOperations.ZeroMemory(secret); }
        }
    }

    private async Task<AgentReply> DispatchAsync(AgentRequest request, PeerAccess peer, CancellationToken token)
    {
        var noLegacyFields = request.Settings is null && request.Workspace is null && request.Monitoring is null;
        var empty = noLegacyFields && request.Compute is null;
        if (request.Operation == AgentProtocol.GetDiagnostics && empty)
        {
            return new(AgentProtocol.Version, AgentError.None, null,
                Diagnostics: await log.ReadRecentAsync(DiagnosticComponent.Agent, token).ConfigureAwait(false));
        }

        var operation = request.Operation;
        var existing = await store.LoadAsync(token).ConfigureAwait(false);
        var config = existing.Value.Compute ?? ComputeConfiguration.Default;
        var result = operation switch
        {
            AgentProtocol.GetState or AgentProtocol.GetMonitoring when empty => AgentError.None,
            AgentProtocol.GetNode when empty && compute is not null => AgentError.None,
            AgentProtocol.UpdateSettings or AgentProtocol.UpdateMonitoring or AgentProtocol.UpdateCompute or
                AgentProtocol.SetComputeControl or AgentProtocol.StoreHarnessCredential or AgentProtocol.MockJob
                when !peer.CanWrite => AgentError.Forbidden,
            AgentProtocol.UpdateSettings when request.Workspace is null && request.Monitoring is null && request.Compute is null &&
                request.Settings is { Monitoring: null, Compute: null } settings && LinkSettings.IsValid(settings) =>
                    await SaveAsync(existing.Value with { ComputePolicy = settings.ComputePolicy }, token).ConfigureAwait(false),
            AgentProtocol.UpdateMonitoring when request.Workspace is null && request.Settings is null && request.Compute is null &&
                request.Monitoring is { } options && LinkSettings.IsValid(options) =>
                    await SaveAsync(existing.Value with { Monitoring = options }, token).ConfigureAwait(false),
            AgentProtocol.NotifyWorkspace when request.Settings is null && request.Monitoring is null && request.Compute is null &&
                request.Workspace is { } change && WorkspaceValidation.IsId(change.WorkspaceId) &&
                (change.PolicyId is null || WorkspaceValidation.IsId(change.PolicyId)) => NotifyWorkspace(change, peer),
            _ when noLegacyFields && request.Compute is { } input && compute is not null && HasSingleInput(input) =>
                await ComputeAsync(operation, input, existing, config, compute, token).ConfigureAwait(false),
            _ => AgentError.InvalidRequest,
        };

        if (result != AgentError.None) { return Reject(result); }

        var current = operation is AgentProtocol.UpdateSettings or AgentProtocol.UpdateMonitoring or AgentProtocol.UpdateCompute or
            AgentProtocol.SetComputeControl ? await store.LoadAsync(token).ConfigureAwait(false) : existing;
        var status = await getStatus(current.State, token).ConfigureAwait(false);
        var includesMonitoring = operation is AgentProtocol.GetMonitoring or AgentProtocol.UpdateMonitoring or AgentProtocol.GetNode;
        var includesCompute = operation is AgentProtocol.GetNode or AgentProtocol.UpdateCompute or AgentProtocol.SetComputeControl or
            AgentProtocol.StoreHarnessCredential or AgentProtocol.MockJob;
        var canChange = peer.CanWrite && current.CanSave;
        return new AgentReply(AgentProtocol.Version, AgentError.None,
            new AgentState(status, current.Value with { Monitoring = null, Compute = null }, canChange),
            includesMonitoring ? monitoring?.Read() : null,
            includesMonitoring && canChange ? current.Value.Monitoring ?? MonitoringOptions.Defaults : null,
            Compute: includesCompute ? compute?.Read() : null,
            EditableCompute: includesCompute && canChange ? current.Value.Compute ?? ComputeConfiguration.Default : null);

        static bool HasSingleInput(ComputeRequest input) =>
            (input.Configuration is null ? 0 : 1) + (input.Control.HasValue ? 1 : 0) +
            (input.Demo.HasValue ? 1 : 0) + (input.CancelJob.HasValue ? 1 : 0) + (input.Credential is null ? 0 : 1) == 1;
    }

    private async Task<AgentError> ComputeAsync(string operation, ComputeRequest input, SettingsResult<MachineSettings> existing,
        ComputeConfiguration config, IComputeRuntime runtime, CancellationToken token)
    {
        if (!existing.CanSave) { return AgentError.SettingsUnavailable; }

        switch (operation)
        {
            case AgentProtocol.UpdateCompute when input.Configuration is { } next && ComputeValidation.IsValid(next):
                return await SaveAsync(existing.Value with { Compute = next }, token).ConfigureAwait(false);
            case AgentProtocol.SetComputeControl when input.Control is { } control && Enum.IsDefined(control):
                return await SaveAsync(existing.Value with { Compute = config with { Control = control } }, token).ConfigureAwait(false);
            case AgentProtocol.StoreHarnessCredential when input.Credential is { } credential && ComputeValidation.IsBearer(credential):
                if (!await runtime.StoreCredentialAsync(config.Harness, credential, token).ConfigureAwait(false))
                {
                    return AgentError.SettingsUnavailable;
                }

                log.Write(DiagnosticEvent.HarnessCredentialStored);
                return AgentError.None;
            case AgentProtocol.MockJob when input.Demo is not null || input.CancelJob is not null:
                return runtime.RequestDemo(config, input.Demo, input.CancelJob) ? AgentError.None : AgentError.Unavailable;
            default:
                return AgentError.InvalidRequest;
        }
    }

    private AgentError NotifyWorkspace(WorkspaceChanged change, PeerAccess peer)
    {
        workspaceChanged?.Invoke(change);
        compute?.ObserveWorkspace(change, peer.SessionId);
        return AgentError.None;
    }

    private async Task<AgentError> SaveAsync(MachineSettings settings, CancellationToken token)
    {
        var saved = await store.TrySaveAsync(settings, token).ConfigureAwait(false);
        log.Write(saved ? DiagnosticEvent.SettingsSaved : DiagnosticEvent.SettingsSaveFailed);
        return saved ? AgentError.None : AgentError.SettingsUnavailable;
    }

    private AgentReply Reject(AgentError error)
    {
        log.Write(DiagnosticEvent.RequestRejected);
        return AgentReply.Failure(error);
    }
}
