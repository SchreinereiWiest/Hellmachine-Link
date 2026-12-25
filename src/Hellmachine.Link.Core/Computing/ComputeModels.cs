using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Core.Computing;

public enum HarnessMode { Disabled, Mock, Pending, DraftTest }
public enum HarnessPhase { Disabled, ContractPending, CredentialMissing, Registering, Reconciling, Online, Offline, InvalidCredentials, Incompatible, TlsRejected, Throttled }
public enum ComputeControl { Resume, Drain, Block, Maintenance, DoNotDisturb, ForceRestricted }
public enum PresenceState { Unknown, SignedIn, Locked, SignedOut, Disconnected, MultipleSessions }
public enum ComputeDisposition { Allow, Restricted, Drain, Blocked, Unknown }
public enum PolicyReason
{
    Available, WorkspaceRestricted, JobClassDenied, MasterDisabled, Gaming, ManualBlock,
    Maintenance, DoNotDisturb, ManualDrain, PresenceUnknown, WorkspaceUnknown, IdleUnknown,
    UnattendedNotConfirmed, PriorityProcess, TelemetryUnknown, JobsUnconfirmed, ServicesUnavailable,
    InsufficientResources, ParallelLimit, ForcedRestricted,
}

public enum ComputeService { Ollama, ComfyUi, Tdarr }
public enum JobKind { Chat, Embedding, Image, Transcode }

public sealed record HarnessConfiguration(HarnessMode Mode, string BaseUrl, int HeartbeatSeconds)
{
    public static HarnessConfiguration Default { get; } = new(HarnessMode.Disabled, "", 10);
}

public sealed record WorkspaceRule(string Id, IReadOnlyList<JobKind> Classes, int CpuReserve, int GpuReserve,
    int VramReserveMiB, int ParallelLimit, IReadOnlyList<string> PriorityProcesses);

public sealed record ComputeConfiguration(HarnessConfiguration Harness, ComputeControl Control, bool AllowUnattended,
    int IdleThresholdSeconds, IReadOnlyList<WorkspaceRule> Rules)
{
    public static ComputeConfiguration Default { get; } = new(HarnessConfiguration.Default, ComputeControl.Resume, false, 300,
    [
        new("cad", [JobKind.Chat, JobKind.Embedding], 40, 50, 4096, 1, []),
        new("office", [JobKind.Chat, JobKind.Embedding, JobKind.Image, JobKind.Transcode], 25, 30, 2048, 2, []),
        new("development", [JobKind.Chat, JobKind.Embedding, JobKind.Image, JobKind.Transcode], 25, 25, 2048, 2, []),
        new("gaming", [], 100, 100, 0, 0, []),
    ]);
}

public sealed record Presence(PresenceState State, uint? SessionId, long? IdleSeconds, DateTimeOffset? MeasuredAtUtc,
    DateTimeOffset? LogonAtUtc = null)
{
    public static Presence Unknown { get; } = new(PresenceState.Unknown, null, null, null);
}

public sealed record Capacity(double? CpuFreePercent, double? GpuFreePercent, long? VramFreeMiB, long? RamFreeMiB)
{
    public static Capacity Unknown { get; } = new(null, null, null, null);
}

public sealed record JobResources(int CpuPercent, int GpuPercent, int VramMiB, int RamMiB);

public sealed record ComputeDecision(ComputeDisposition Disposition, PolicyReason Reason,
    IReadOnlyList<JobKind> AllowedClasses, int CpuReserve, int GpuReserve, int VramReserveMiB, int ParallelLimit)
{
    public bool PermitsOffers => Disposition is ComputeDisposition.Allow or ComputeDisposition.Restricted;
}

public sealed record HarnessStatus(HarnessPhase Phase, DateTimeOffset? LastSeenUtc, DateTimeOffset? NextAttemptUtc);
public sealed record ComputeStatus(Guid? NodeId, HarnessStatus Connection, ComputeDecision Policy, PresenceState Presence,
    long? IdleSeconds, string? WorkspaceId, Capacity Capacity, IReadOnlyList<ComputeService> Services,
    IReadOnlyList<JobReport> Jobs, ComputeControl Control, bool Synthetic, HarnessMode Mode = HarnessMode.Disabled);

public static class ComputeValidation
{
    public static bool IsValid(ComputeConfiguration value) =>
        value.Harness is not null && IsValid(value.Harness) && Enum.IsDefined(value.Control) &&
        value.IdleThresholdSeconds is >= 60 and <= 3600 && value.Rules.Count is >= 1 and <= 16 &&
        value.Rules.All(RuleIsValid) &&
        value.Rules.Sum(rule => rule.PriorityProcesses.Count) <= 48 &&
        value.Rules.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count() == value.Rules.Count;

    public static bool IsValid(HarnessConfiguration value) =>
        Enum.IsDefined(value.Mode) && value.HeartbeatSeconds is >= 5 and <= 120 &&
        value.BaseUrl.Length <= 320 && (value.BaseUrl.Length == 0
            ? value.Mode != HarnessMode.DraftTest : NormalizeBase(value.BaseUrl) is not null);

    public static Uri? NormalizeBase(string value)
    {
        if (value.Length > 320 || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath.Contains('%'))
        {
            return null;
        }

        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
    }

    private static bool RuleIsValid(WorkspaceRule? rule) => rule is not null && WorkspaceValidation.IsId(rule.Id) &&
        rule.Classes.Count <= 4 && rule.Classes.All(Enum.IsDefined) && rule.Classes.Distinct().Count() == rule.Classes.Count &&
        rule.CpuReserve is >= 0 and <= 100 && rule.GpuReserve is >= 0 and <= 100 &&
        rule.VramReserveMiB is >= 0 and <= 262144 && rule.ParallelLimit is >= 0 and <= 8 &&
        rule.PriorityProcesses.Count <= 12 && rule.PriorityProcesses.All(IsProcessName);

    private static bool IsProcessName(string? value) => value is { Length: >= 1 and <= 64 } &&
        value == value.Trim() && value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ' ');

    public static bool IsBearer(ReadOnlySpan<byte> token)
    {
        if (token.Length is < 16 or > 2048) { return false; }
        foreach (var b in token)
        {
            if (!(char.IsAsciiLetterOrDigit((char)b) || (char)b is '-' or '.' or '_' or '~' or '+' or '/' or '='))
            {
                return false;
            }
        }

        return true;
    }
}
