using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Monitoring;

namespace Hellmachine.Link.Core.Computing;

public sealed record PolicyInputs(bool Enabled, Presence Presence, string? WorkspaceId, string? RuleId,
    bool? PriorityProcessActive, Capacity Capacity, bool JobsReconciled, bool ServiceReady, int ActiveJobs);

public static class ComputePolicyEngine
{
    private static readonly JobKind[] AllClasses = Enum.GetValues<JobKind>();

    public static ComputeDecision Evaluate(ComputeConfiguration config, PolicyInputs inputs, DateTimeOffset now)
    {
        ComputeDecision Stop(PolicyReason reason, bool uncertain = false) => new(
            inputs.ActiveJobs > 0 ? ComputeDisposition.Drain : uncertain ? ComputeDisposition.Unknown : ComputeDisposition.Blocked,
            reason, [], 0, 0, 0, 0);

        switch (config.Control)
        {
            case ComputeControl.Block: return Stop(PolicyReason.ManualBlock);
            case ComputeControl.Maintenance: return Stop(PolicyReason.Maintenance);
            case ComputeControl.DoNotDisturb: return Stop(PolicyReason.DoNotDisturb);
            case ComputeControl.Drain: return new(ComputeDisposition.Drain, PolicyReason.ManualDrain, [], 0, 0, 0, 0);
        }

        if (!inputs.Enabled) { return Stop(PolicyReason.MasterDisabled); }
        if (inputs.WorkspaceId == "gaming" || inputs.RuleId == "gaming") { return Stop(PolicyReason.Gaming); }

        var presence = inputs.Presence;
        if (presence.MeasuredAtUtc is not { } measured || measured > now || now - measured > TimeSpan.FromSeconds(12) ||
            presence.State is PresenceState.Unknown or PresenceState.Disconnected or PresenceState.MultipleSessions)
        {
            return Stop(PolicyReason.PresenceUnknown, true);
        }

        var signedOut = presence.State == PresenceState.SignedOut;
        var workspace = inputs.RuleId ?? inputs.WorkspaceId;
        var rule = config.Rules.FirstOrDefault(item => item.Id == workspace);
        if (!signedOut && (inputs.WorkspaceId is null || rule is null)) { return Stop(PolicyReason.WorkspaceUnknown, true); }
        if (!signedOut && presence.IdleSeconds is null) { return Stop(PolicyReason.IdleUnknown, true); }
        if ((signedOut || presence.State == PresenceState.Locked) && (!config.AllowUnattended ||
            (!signedOut && presence.IdleSeconds < config.IdleThresholdSeconds)))
        {
            return Stop(PolicyReason.UnattendedNotConfirmed);
        }

        if (inputs.PriorityProcessActive != false)
        {
            return Stop(PolicyReason.PriorityProcess, inputs.PriorityProcessActive is null);
        }

        if (!inputs.JobsReconciled) { return Stop(PolicyReason.JobsUnconfirmed, true); }
        if (!inputs.ServiceReady) { return Stop(PolicyReason.ServicesUnavailable, true); }
        if (inputs.Capacity.CpuFreePercent is null || inputs.Capacity.RamFreeMiB is null)
        {
            return Stop(PolicyReason.TelemetryUnknown, true);
        }

        var idleRule = signedOut || presence.State == PresenceState.Locked;
        IReadOnlyList<JobKind> classes = signedOut ? AllClasses : rule!.Classes;
        var cpu = idleRule ? 0 : rule!.CpuReserve;
        var gpu = idleRule ? 0 : rule!.GpuReserve;
        var vram = idleRule ? 0 : rule!.VramReserveMiB;
        var parallel = signedOut ? 4 : rule!.ParallelLimit;

        if (classes.Count == 0) { return Stop(PolicyReason.JobClassDenied); }
        if (inputs.ActiveJobs >= parallel) { return Stop(PolicyReason.ParallelLimit); }
        if (inputs.Capacity.CpuFreePercent <= cpu || inputs.Capacity.RamFreeMiB <= 0)
        {
            return Stop(PolicyReason.InsufficientResources);
        }

        if (config.Control == ComputeControl.ForceRestricted)
        {
            if (inputs.ActiveJobs >= 1) { return Stop(PolicyReason.ParallelLimit); }
            return new(ComputeDisposition.Restricted, PolicyReason.ForcedRestricted,
                classes, Math.Max(cpu, 25), Math.Max(gpu, 25), Math.Max(vram, 1024), Math.Min(parallel, 1));
        }

        var restricted = !idleRule || classes.Count < 4;
        return new(restricted ? ComputeDisposition.Restricted : ComputeDisposition.Allow,
            restricted ? PolicyReason.WorkspaceRestricted : PolicyReason.Available, classes, cpu, gpu, vram, parallel);
    }

    public static bool Fits(ComputeDecision decision, Capacity available, JobOffer offer,
        IReadOnlyList<JobOffer> running)
    {
        if (!decision.PermitsOffers || !decision.AllowedClasses.Contains(offer.Kind) ||
            running.Count >= decision.ParallelLimit)
        {
            return false;
        }

        var demand = offer.Resources;
        return available.CpuFreePercent >= decision.CpuReserve + demand.CpuPercent + running.Sum(job => job.Resources.CpuPercent) &&
            available.RamFreeMiB >= demand.RamMiB + running.Sum(job => job.Resources.RamMiB) &&
            (demand.GpuPercent == 0 || available.GpuFreePercent >=
                decision.GpuReserve + demand.GpuPercent + running.Sum(job => job.Resources.GpuPercent)) &&
            (demand.VramMiB == 0 || available.VramFreeMiB >=
                decision.VramReserveMiB + demand.VramMiB + running.Sum(job => job.Resources.VramMiB));
    }

    public static Capacity FromHardware(HardwareSnapshot hardware)
    {
        var cpu = hardware.Cpu.State == ReadingState.Fresh ? hardware.Cpu.Value?.LoadPercent : null;
        var ram = hardware.Memory.State == ReadingState.Fresh ? hardware.Memory.Value?.AvailableBytes / 1048576 : null;
        var gpu = hardware.Gpus.State == ReadingState.Fresh
            ? hardware.Gpus.Value?.Where(item => item.LoadPercent.HasValue && item.TotalBytes >= item.UsedBytes)
                .MaxBy(item => item.TotalBytes - item.UsedBytes) : null;
        return new(Free(cpu), Free(gpu?.LoadPercent), (gpu?.TotalBytes - gpu?.UsedBytes) / 1048576, ram);
    }

    private static double? Free(double? used) => used is >= 0 and <= 100 ? 100 - used : null;
}
