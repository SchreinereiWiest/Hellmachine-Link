using System.Globalization;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Desktop.Monitoring;

namespace Hellmachine.Link.Desktop.Computing;

internal sealed record DisplayOption<T>(T Value, string Label);
internal sealed record JobRow(Guid Id, string Service, string Type, string State, string Progress, string Runtime, bool CanCancel);

internal static class ComputePresentation
{
    internal static IReadOnlyList<DisplayOption<ComputeControl>> Controls { get; } =
    [
        new(ComputeControl.Resume, "Fortsetzen"), new(ComputeControl.Drain, "Drain"), new(ComputeControl.Block, "Sperren"),
        new(ComputeControl.Maintenance, "Wartung"), new(ComputeControl.DoNotDisturb, "Nicht stören"),
        new(ComputeControl.ForceRestricted, "Eingeschränkter Override"),
    ];

    internal static IReadOnlyList<DisplayOption<JobKind>> Demonstrations { get; } =
    [
        new(JobKind.Chat, "Ollama · Chat"), new(JobKind.Embedding, "Ollama · Embedding"),
        new(JobKind.Image, "ComfyUI · Bild"), new(JobKind.Transcode, "Tdarr · Transcode"),
    ];

    public static string Harness(HarnessStatus? status) => status?.Phase switch
    {
        HarnessPhase.Disabled => "Aus",
        HarnessPhase.ContractPending => "API-Freigabe offen",
        HarnessPhase.CredentialMissing => "Token fehlt",
        HarnessPhase.Registering => "Registrierung",
        HarnessPhase.Reconciling => "Synchronisierung",
        HarnessPhase.Online => "Verbunden",
        HarnessPhase.Offline => "Offline",
        HarnessPhase.InvalidCredentials => "Token abgelehnt",
        HarnessPhase.Incompatible => "Vertrag inkompatibel",
        HarnessPhase.TlsRejected => "TLS abgelehnt",
        HarnessPhase.Throttled => "Wiederholung verzögert",
        _ => "Unbekannt",
    };

    public static string Contact(HarnessStatus? status) => status is null ? "—" :
        $"Letzter Kontakt {MonitorPresentation.Time(status.LastSeenUtc)} · Nächster Versuch {MonitorPresentation.Time(status.NextAttemptUtc)}";

    public static string Policy(ComputeDecision? decision) => decision?.Disposition switch
    {
        ComputeDisposition.Allow => "Compute freigegeben",
        ComputeDisposition.Restricted => "Compute eingeschränkt",
        ComputeDisposition.Drain => "Drain aktiv",
        ComputeDisposition.Blocked => "Neue Jobs gesperrt",
        _ => "Verfügbarkeit unbekannt",
    };

    public static string Why(ComputeDecision? decision) => decision?.Reason switch
    {
        PolicyReason.Available => "Sichere lokale Verfügbarkeit bestätigt.",
        PolicyReason.WorkspaceRestricted => "Workspace-Klassen und Ressourcenreserven gelten.",
        PolicyReason.JobClassDenied => "Job-Klasse im aktiven Profil gesperrt.",
        PolicyReason.MasterDisabled => "Maschinenrichtlinie sperrt neue Jobs.",
        PolicyReason.Gaming => "Gaming sperrt neue Jobs.",
        PolicyReason.ManualBlock => "Manuell gesperrt.",
        PolicyReason.Maintenance => "Wartungsmodus aktiv.",
        PolicyReason.DoNotDisturb => "Nicht stören aktiv.",
        PolicyReason.ManualDrain => "Laufende Jobs dürfen kontrolliert auslaufen.",
        PolicyReason.PresenceUnknown => "Windows-Sitzung nicht sicher bestätigt.",
        PolicyReason.WorkspaceUnknown => "Workspace der aktiven Sitzung fehlt oder ist veraltet.",
        PolicyReason.IdleUnknown => "Idle-Zeitpunkt fehlt.",
        PolicyReason.UnattendedNotConfirmed => "Unbeaufsichtigte Freigabe nicht bestätigt.",
        PolicyReason.PriorityProcess => "Prioritätsprozess aktiv oder nicht sicher prüfbar.",
        PolicyReason.TelemetryUnknown => "Ressourcen fehlen oder sind veraltet.",
        PolicyReason.JobsUnconfirmed => "Job-Journal oder Gegenstelle noch nicht abgeglichen.",
        PolicyReason.ServicesUnavailable => "Für diesen Modus ist kein Job-Adapter verfügbar.",
        PolicyReason.InsufficientResources => "Die lokale Reserve ist erreicht.",
        PolicyReason.ParallelLimit => "Parallelitätsgrenze erreicht.",
        PolicyReason.ForcedRestricted => "Manueller Override mit erhöhten Reserven.",
        _ => "Warte auf den Agenten.",
    };

    public static string Presence(ComputeStatus? status)
    {
        var label = status?.Presence switch
        {
            PresenceState.SignedIn => "Angemeldet und entsperrt",
            PresenceState.Locked => "Gesperrt",
            PresenceState.SignedOut => "Abgemeldet",
            PresenceState.Disconnected => "Getrennt",
            PresenceState.MultipleSessions => "Mehrere Sitzungen",
            _ => "Unbekannt",
        };
        return $"Sitzung {label} · Idle {Number(status?.IdleSeconds, "s")}" +
            (status?.Synthetic == true ? " · Simulation" : "");
    }

    public static string Capacity(Capacity? value) =>
        $"Frei · CPU {Number(value?.CpuFreePercent, "%")} · GPU {Number(value?.GpuFreePercent, "%")} · " +
        $"VRAM {Number(value?.VramFreeMiB, "MiB")} · RAM {Number(value?.RamFreeMiB, "MiB")}";

    public static string Reserves(ComputeDecision? policy) => policy is null ? "—" :
        $"Reserve · CPU {policy.CpuReserve} % · GPU {policy.GpuReserve} % · VRAM {policy.VramReserveMiB} MiB · Parallelität {policy.ParallelLimit}";

    public static IReadOnlyList<JobRow> Jobs(IReadOnlyList<JobReport> entries) => entries.Select(job => new JobRow(
        job.JobId, job.Service.ToString(), job.Kind.ToString(), Phase(job),
        Number(job.Progress, "%"), Number(job.ElapsedSeconds, "s"), JobContract.IsActive(job.Phase))).ToArray();

    private static string Phase(JobReport job) => job.Phase switch
    {
        JobPhase.Acknowledged => "Bestätigt",
        JobPhase.Running => "Läuft",
        JobPhase.CancelRequested => "Abbruch angefragt",
        JobPhase.Succeeded => "Erfolgreich",
        JobPhase.Rejected => $"Abgelehnt · {job.Reason}",
        JobPhase.Cancelled => "Abgebrochen",
        JobPhase.Interrupted => "Unterbrochen",
        _ => "Fehler",
    };

    private static string Number(double? value, string unit) =>
        value is { } number ? $"{number.ToString("0.#", CultureInfo.CurrentCulture)} {unit}" : "—";
}
