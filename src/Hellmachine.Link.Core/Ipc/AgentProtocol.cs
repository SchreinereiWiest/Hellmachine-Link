using System.Text.Json.Serialization;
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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MonitoringOptions? Monitoring = null);
public sealed record AgentState(AgentStatus Status, MachineSettings Settings, bool CanChangeSettings);
public sealed record AgentReply(int Version, AgentError Error, AgentState? State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MonitoringSnapshot? Monitoring = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MonitoringOptions? EditableMonitoring = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DiagnosticEntry>? Diagnostics = null)
{
    public static AgentReply Failure(AgentError error) => new(AgentProtocol.Version, error, null);
}

public readonly record struct PeerAccess(bool CanRead, bool CanWrite);
