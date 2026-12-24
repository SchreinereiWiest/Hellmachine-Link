using System.ComponentModel;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;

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
    private (string WorkspaceId, DateTimeOffset AgentStarted)? acknowledgedWorkspace;
    private bool workspaceUnsupported;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool CanChangeAutostart => installed && user.CanSave;
    public bool StartWithWindows => user.Value.StartWithWindows;
    public int RefreshSeconds => user.Value.RefreshSeconds;
    public bool CanChangeMachineSettings => state?.CanChangeSettings == true;
    public bool AllowNewJobs => state?.Settings.ComputePolicy.AllowNewJobs == true;
    public string Connection => connection;
    public WorkspaceManager Workspaces => workspaces;
    public string DashboardWorkspace => workspaces.Active.Name;
    public string AgentIndicator => state is null ? "Agent offline" : "Agent online";
    public string ComputeIndicator => state is null ? "Compute —" : AllowNewJobs ? "Jobs erlaubt" : "Jobs gesperrt";
    public string WorkspaceSync => workspaceUnsupported ? "Workspace ist lokal aktiv. Der Agent unterstützt die Meldung noch nicht."
        : state is { } current && acknowledgedWorkspace == (workspaces.Active.Id, current.Status.StartedAtUtc)
            ? "Agent hat den Workspace-Wechsel bestätigt."
            : "Workspace ist lokal aktiv. Agent-Bestätigung steht aus.";
    public string WindowsSession => FormatAvailability(state?.Status.Diagnostics.WindowsSession);
    public string Network => FormatAvailability(state?.Status.Diagnostics.Network);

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
        Apply(await agent.GetStateAsync(cancellationToken));
        if (state is not { } current)
        {
            workspaceUnsupported = false;
            return;
        }

        var change = (workspaces.Active.Id, current.Status.StartedAtUtc);
        if (acknowledgedWorkspace == change) { return; }
        var notification = await agent.NotifyWorkspaceAsync(new(change.Id), cancellationToken);
        workspaceUnsupported = notification.Error is AgentError.InvalidRequest or AgentError.UnsupportedVersion;
        if (notification.Error == AgentError.None && notification.State?.Status.StartedAtUtc == change.StartedAtUtc)
        {
            acknowledgedWorkspace = change;
        }

        Notify();
    }

    public void RefreshWorkspaceLabel() => Notify();

    public async Task SaveMachinePolicyAsync(bool allowNewJobs, CancellationToken cancellationToken)
    {
        if (state is not { CanChangeSettings: true } current)
        {
            return;
        }

        var settings = current.Settings with { ComputePolicy = current.Settings.ComputePolicy with { AllowNewJobs = allowNewJobs } };
        Apply(await agent.UpdateSettingsAsync(settings, cancellationToken));
    }

    public async Task SaveAutostartAsync(bool enabled, CancellationToken cancellationToken)
    {
        var next = user.Value with { StartWithWindows = enabled };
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
