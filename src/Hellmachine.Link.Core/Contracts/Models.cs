using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Core.Contracts;

public sealed record Workspace(string Id, string Name, IReadOnlyList<AppDefinition> Apps);
public sealed record AppDefinition(string Id, string Name, MonitorRule? Placement);
public sealed record MonitorRule(string MonitorId, int LeftPercent, int WidthPercent);
public sealed record ComputePolicy(bool AllowNewJobs);

public enum JobState
{
    Unknown,
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

public enum ReadingState
{
    Unknown,
    Fresh,
    Stale,
}

public sealed record Reading<T>(ReadingState State, T? Value, DateTimeOffset? MeasuredAtUtc) where T : struct;

public sealed record TelemetrySnapshot(
    Reading<double> CpuPercent,
    Reading<double> GpuPercent,
    Reading<long> MemoryUsedBytes,
    Reading<long> StorageFreeBytes)
{
    public static TelemetrySnapshot Unknown { get; } = new(
        new(ReadingState.Unknown, null, null),
        new(ReadingState.Unknown, null, null),
        new(ReadingState.Unknown, null, null),
        new(ReadingState.Unknown, null, null));
}

public enum AgentMode
{
    Simulation,
    WindowsService,
}

public sealed record AgentStatus(
    string Version,
    AgentMode Mode,
    DateTimeOffset StartedAtUtc,
    LocalStatus Diagnostics,
    TelemetrySnapshot Telemetry,
    SettingsState SettingsState);
