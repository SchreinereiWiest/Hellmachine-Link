using System.Text.Json.Serialization;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Core.Ipc;

public static class AgentProtocol
{
    public const int Version = 1;
    public const string GetState = "getState";
    public const string UpdateSettings = "updateSettings";
    public const string NotifyWorkspace = "workspaceChanged";
    public const string GetMonitoring = "getMonitoring";
    public const string UpdateMonitoring = "updateMonitoring";
    public const string GetDiagnostics = "getDiagnostics";
    public const string GetNode = "getNode";
    public const string UpdateCompute = "updateCompute";
    public const string SetComputeControl = "setComputeControl";
    public const string StoreHarnessCredential = "storeHarnessCredential";
    public const string MockJob = "mockJob";
}

public enum AgentError
{
    None,
    InvalidRequest,
    UnsupportedVersion,
    Forbidden,
    SettingsUnavailable,
    Timeout,
    Unavailable,
}

public sealed record AgentRequest(int Version, string Operation, MachineSettings? Settings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceChanged? Workspace = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MonitoringOptions? Monitoring = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ComputeRequest? Compute = null);
public sealed record AgentState(AgentStatus Status, MachineSettings Settings, bool CanChangeSettings);
public sealed record AgentReply(int Version, AgentError Error, AgentState? State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MonitoringSnapshot? Monitoring = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MonitoringOptions? EditableMonitoring = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DiagnosticEntry>? Diagnostics = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ComputeStatus? Compute = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ComputeConfiguration? EditableCompute = null)
{
    public static AgentReply Failure(AgentError error) => new(AgentProtocol.Version, error, null);
}

public sealed record ComputeRequest(ComputeConfiguration? Configuration = null, ComputeControl? Control = null,
    JobKind? Demo = null, Guid? CancelJob = null, byte[]? Credential = null);

public readonly record struct PeerAccess(bool CanRead, bool CanWrite, uint? SessionId = null);

public interface IComputeRuntime
{
    ComputeStatus Read();
    void ObserveWorkspace(WorkspaceChanged change, uint? sessionId);
    bool RequestDemo(ComputeConfiguration options, JobKind? kind, Guid? cancelJob);
    Task<bool> StoreCredentialAsync(HarnessConfiguration options, byte[] credential, CancellationToken token);
}
