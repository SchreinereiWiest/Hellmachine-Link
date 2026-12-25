using System.ComponentModel;
using System.Windows.Media;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;
using Hellmachine.Link.Desktop.Monitoring;
using Hellmachine.Link.Desktop.Computing;
using Hellmachine.Link.Windows.Monitoring;

namespace Hellmachine.Link.Desktop;

internal sealed class MainWindowViewModel(
    bool installed,
    AgentPipeClient agent,
    JsonSettingsStore<UserSettings> userStore,
    SettingsResult<UserSettings> userSettings,
    DiagnosticLog log,
    WorkspaceManager workspaces)
    : INotifyPropertyChanged
{
    private SettingsResult<UserSettings> user = userSettings;
    private AgentState? state;
    private string connection = "Agent wird gesucht …";
    private (string WorkspaceId, string? PolicyId, DateTimeOffset AgentStarted)? acknowledgedWorkspace;
    private DateTimeOffset workspaceReported;
    private bool workspaceUnsupported;
    private bool workspaceSending;
    private bool workspacePending;
    private MonitoringSnapshot? monitor;
    private MonitoringOptions? editableMonitoring;
    private DateTimeOffset? lastContact;
    private DateTimeOffset? agentStarted;
    private DateTimeOffset? legacyAgent;
    private DateTimeOffset? preComputeAgent;
    private ComputeStatus? compute;
    private ComputeConfiguration? editableCompute;
    private IReadOnlyList<ResourceStatus> desktopShares = [];
    private IReadOnlyList<DiagnosticEntry> agentEntries = [];
    private readonly ResourceChecks interactiveChecks = new(new LocalResourceProbe(), TimeProvider.System, TimeSpan.FromSeconds(2));

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool CanChangeAutostart => installed && user.CanSave;
    public bool CanChangeUserSettings => user.CanSave;
    public bool StartWithWindows => user.Value.StartWithWindows;
    public int RefreshSeconds => user.Value.RefreshSeconds;
    public bool CanChangeMachineSettings => state?.CanChangeSettings == true;
    public bool AllowNewJobs => state?.Settings.ComputePolicy.AllowNewJobs == true;
    public string Connection => connection;
    public WorkspaceManager Workspaces => workspaces;
    public string DashboardWorkspace => workspaces.Active.Name;
    public string AgentIndicator => state is null ? "Agent offline" : "Agent online";
    public string ComputeIndicator => state is null ? "Compute offline" : ComputePresentation.Policy(compute?.Policy);
    public string HarnessIndicator => state is null ? "Harness —" :
        (compute?.Mode == HarnessMode.Mock ? "Mock " : compute?.Mode == HarnessMode.DraftTest ? "Harness-Test " : "Harness ") +
        ComputePresentation.Harness(compute?.Connection);
    public string HarnessContact => ComputePresentation.Contact(compute?.Connection);
    public string NodeIdentity => compute?.NodeId?.ToString("D") ?? "—";
    public string PolicyInfo => state is null ? "Agent offline. Lokaler Zustand wird erneut abgefragt." : ComputePresentation.Why(compute?.Policy);
    public string ComputePresence => ComputePresentation.Presence(state is null ? null : compute);
    public string ComputeCapacity => ComputePresentation.Capacity(state is null ? null : compute?.Capacity);
    public string ComputeReserves => ComputePresentation.Reserves(state is null ? null : compute?.Policy);
    public string ComputeServices => compute?.Services is { Count: > 0 } list
        ? $"Mock-Adapter · {string.Join(" · ", list)}" : "Job-Adapter ausstehend";
    public IReadOnlyList<JobRow> ComputeJobs => ComputePresentation.Jobs(compute?.Jobs ?? []);
    public bool CanEditCompute => state?.CanChangeSettings == true && editableCompute is not null;
    public bool CanRunDemo => CanEditCompute && editableCompute?.Harness.Mode == HarnessMode.Mock &&
        compute?.Connection.Phase == HarnessPhase.Online;
    public ComputeControl CurrentControl => compute?.Control ?? ComputeControl.Resume;
    public ComputeConfiguration? EditableCompute => CanEditCompute ? editableCompute : null;
    public string WorkspaceSync => workspaceUnsupported ? "Workspace ist lokal aktiv. Der Agent unterstützt die Meldung noch nicht."
        : state is { } current && acknowledgedWorkspace == (workspaces.Active.Id, workspaces.Active.ComputePolicyId, current.Status.StartedAtUtc)
            ? "Agent hat den Workspace-Wechsel bestätigt."
            : "Workspace ist lokal aktiv. Agent-Bestätigung steht aus.";
    public string WindowsSession => FormatAvailability(state?.Status.Diagnostics.WindowsSession);
    public string LastContact => $"Letzter Agent-Kontakt {MonitorPresentation.Time(lastContact)}";
    public MonitoringOptions? EditableMonitoring => state?.CanChangeSettings == true ? editableMonitoring : null;
    public bool CanEditMonitoring => EditableMonitoring is not null;
    public IReadOnlyList<InterfaceOption> Adapters => DisplayMonitor?.Network?.Adapters ?? [];
    private MonitoringSnapshot? DisplayMonitor => state is null ? monitor?.Expire(DateTimeOffset.UtcNow, TimeSpan.Zero) : monitor;
    private HardwareSnapshot Hardware => DisplayMonitor?.Hardware ?? HardwareSnapshot.Empty;
    public IReadOnlyList<MetricCard> Cards => MonitorPresentation.Cards(Hardware, DisplayMonitor?.Network);
    public string LiveTelemetry => MonitorPresentation.Topbar(Hardware);
    public string Uptime => MonitorPresentation.Uptime(Hardware);
    public string PowerStatus => MonitorPresentation.Power(Hardware);
    public Geometry CpuTrend => MonitorPresentation.Trend(DisplayMonitor?.History ?? [], point => point.Cpu);
    public Geometry GpuTrend => MonitorPresentation.Trend(DisplayMonitor?.History ?? [], point => point.Gpu);
    public Geometry RamTrend => MonitorPresentation.Trend(DisplayMonitor?.History ?? [], point => point.Memory);
    public IReadOnlyList<NetworkCard> NetworkCards =>
        [MonitorPresentation.Network("Management", DisplayMonitor?.Network?.Management),
         MonitorPresentation.Network("Servernetz", DisplayMonitor?.Network?.Server)];
    public IReadOnlyList<ResourceRow> Resources => MonitorPresentation.Resources(DisplayMonitor?.Network, desktopShares, state is null);
    public bool CanCheckShares => state is not null &&
        DisplayMonitor?.Network?.Resources.Any(resource => resource.Target.Kind == ResourceKind.Smb) == true;

    public string MachineSettingsInfo => state?.Status.SettingsState switch
    {
        SettingsState.Invalid or SettingsState.UnsupportedVersion or SettingsState.Unreadable =>
            "Agent-Konfiguration prüfen. Sichere Standardwerte sind aktiv.",
        _ when state is { CanChangeSettings: false } =>
            "Zum Ändern der Maschinenrichtlinie sind erhöhte Rechte erforderlich.",
        _ => "Die Einstellung steuert die spätere Job-Annahme.",
    };

    public string UserSettingsInfo { get; private set; } = userSettings.CanSave
        ? string.Empty
        : "Benutzereinstellungen prüfen. Sichere Standardwerte sind aktiv.";

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var knownLegacy = legacyAgent.HasValue && legacyAgent == agentStarted;
        var noCompute = preComputeAgent.HasValue && preComputeAgent == agentStarted;
        var reply = knownLegacy ? await agent.GetStateAsync(cancellationToken) :
            noCompute ? await agent.GetMonitoringAsync(cancellationToken) : await agent.GetNodeAsync(cancellationToken);
        if (!knownLegacy && !noCompute && reply.Error == AgentError.InvalidRequest)
        {
            reply = await agent.GetMonitoringAsync(cancellationToken);
            preComputeAgent = reply.State?.Status.StartedAtUtc;
        }

        if (!knownLegacy && reply.Error == AgentError.InvalidRequest)
        {
            reply = await agent.GetStateAsync(cancellationToken);
            legacyAgent = reply.State?.Status.StartedAtUtc;
        }

        Apply(reply);
        if (state is not { } current)
        {
            workspaceUnsupported = false;
            return;
        }

        var change = (workspaces.Active.Id, workspaces.Active.ComputePolicyId, current.Status.StartedAtUtc);
        if (acknowledgedWorkspace == change && DateTimeOffset.UtcNow - workspaceReported < TimeSpan.FromSeconds(30)) { return; }
        await ReportWorkspaceAsync(cancellationToken);
    }

    public async Task ReportWorkspaceAsync(CancellationToken token)
    {
        workspacePending = true;
        if (workspaceSending) { return; }
        workspaceSending = true;
        try
        {
            while (workspacePending)
            {
                workspacePending = false;
                var active = workspaces.Active;
                var legacy = preComputeAgent.HasValue && preComputeAgent == agentStarted ||
                    legacyAgent.HasValue && legacyAgent == agentStarted;
                var notification = await agent.NotifyWorkspaceAsync(new(active.Id, legacy ? null : active.ComputePolicyId), token);
                workspaceUnsupported = notification.Error is AgentError.InvalidRequest or AgentError.UnsupportedVersion;
                if (notification is { Error: AgentError.None, State.Status: var received })
                {
                    acknowledgedWorkspace = (active.Id, active.ComputePolicyId, received.StartedAtUtc);
                    workspaceReported = DateTimeOffset.UtcNow;
                }

                Notify();
            }
        }
        finally { workspaceSending = false; }
    }

    public async Task<bool> UpdateComputeAsync(ComputeConfiguration next, CancellationToken token) =>
        ApplyCompute(await agent.UpdateComputeAsync(next, token));

    public async Task<bool> SetComputeControlAsync(ComputeControl control, CancellationToken token) =>
        ApplyCompute(await agent.SetComputeControlAsync(control, token));

    public async Task<bool> StoreHarnessCredentialAsync(byte[] secret, CancellationToken token) =>
        ApplyCompute(await agent.StoreHarnessCredentialAsync(secret, token));

    public async Task<bool> RequestDemoAsync(JobKind? kind, Guid? cancel, CancellationToken token) =>
        ApplyCompute(await agent.RequestDemoAsync(kind, cancel, token));

    private bool ApplyCompute(AgentReply reply)
    {
        if (reply.Error != AgentError.None) { return false; }
        Apply(reply);
        return true;
    }

    public async Task<bool> SaveMonitoringAsync(MonitoringOptions options, CancellationToken token)
    {
        if (!CanEditMonitoring) { return false; }
        var reply = await agent.UpdateMonitoringAsync(options, token);
        if (reply.Error != AgentError.None) { return false; }
        Apply(reply);
        return true;
    }

    public async Task CheckSharesAsync(CancellationToken token)
    {
        if (!CanCheckShares) { return; }
        var targets = DisplayMonitor?.Network?.Resources.Where(resource => resource.Target.Kind == ResourceKind.Smb)
            .Select(resource => resource.Target).ToArray() ?? [];
        desktopShares = await interactiveChecks.PollAsync(targets, token);
        Notify();
    }

    public async Task<IReadOnlyList<DiagnosticEntry>> ReadDiagnosticsAsync(CancellationToken token)
    {
        var desktop = log.ReadRecentAsync(DiagnosticComponent.Desktop, token);
        if (state is not null)
        {
            var reply = await agent.GetDiagnosticsAsync(token);
            if (reply.Diagnostics is { } entries) { agentEntries = entries; }
        }

        return agentEntries.Concat(await desktop).OrderByDescending(entry => entry.Utc).ToArray();
    }

    public void RefreshWorkspaceLabel() => Notify();

    public async Task SaveMachinePolicyAsync(bool allowNewJobs, CancellationToken cancellationToken)
    {
        if (state is not { CanChangeSettings: true } current)
        {
            return;
        }

        var settings = current.Settings with { ComputePolicy = current.Settings.ComputePolicy with { AllowNewJobs = allowNewJobs } };
        var reply = await agent.UpdateSettingsAsync(settings, cancellationToken);
        if (reply.Error == AgentError.None) { Apply(reply); }
    }

    public Task SaveAutostartAsync(bool enabled, CancellationToken token) =>
        SaveUserSettingsAsync(user.Value with { StartWithWindows = enabled }, token);

    public Task SaveRefreshIntervalAsync(int seconds, CancellationToken token) =>
        SaveUserSettingsAsync(user.Value with { RefreshSeconds = seconds }, token);

    private async Task SaveUserSettingsAsync(UserSettings next, CancellationToken cancellationToken)
    {
        if (await userStore.TrySaveAsync(next, cancellationToken))
        {
            user = new(next, SettingsState.Loaded);
            UserSettingsInfo = "Gespeichert.";
            log.Write(DiagnosticEvent.SettingsSaved);
        }
        else
        {
            user = await userStore.LoadAsync(cancellationToken);
            UserSettingsInfo = "Die Einstellung konnte nicht gespeichert werden.";
            log.Write(DiagnosticEvent.SettingsSaveFailed);
        }

        Notify();
    }

    private void Apply(AgentReply reply)
    {
        state = reply.State;
        if (state is { } currentState)
        {
            lastContact = DateTimeOffset.UtcNow;
            if (agentStarted != currentState.Status.StartedAtUtc)
            {
                monitor = null;
                editableMonitoring = null;
                compute = null;
                editableCompute = null;
                agentStarted = currentState.Status.StartedAtUtc;
            }

            if (reply.Compute is { } nextCompute)
            {
                compute = nextCompute;
                editableCompute = reply.EditableCompute;
            }

            if (reply.Monitoring is { } measured)
            {
                monitor = measured;
                editableMonitoring = reply.EditableMonitoring;
            }
        }

        connection = reply.Error switch
        {
            AgentError.None when state is { } current => $"Agent {current.Status.Version} ({FormatMode(current)})",
            AgentError.UnsupportedVersion => "Agent und Desktop verwenden unterschiedliche IPC-Versionen.",
            AgentError.Forbidden => "Der Agent erlaubt diesen Zugriff nicht.",
            AgentError.Timeout => "Agent antwortet nicht. Die Verbindung wird erneut versucht.",
            AgentError.SettingsUnavailable => "Die Maschinenrichtlinie konnte nicht gespeichert werden.",
            _ => "Agent derzeit nicht erreichbar.",
        };
        Notify();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    private static string FormatMode(AgentState current) =>
        current.Status.Mode == Core.Contracts.AgentMode.WindowsService ? "Windows-Dienst" : "Simulation";

    private static string FormatAvailability(Availability? availability) => availability switch
    {
        Availability.Available => "Verfügbar",
        Availability.Unavailable => "Nicht verfügbar",
        _ => "Unbekannt",
    };
}
