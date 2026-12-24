using System.ComponentModel;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Desktop;

internal sealed class MainWindowViewModel(
    bool installed,
    AgentPipeClient agent,
    JsonSettingsStore<UserSettings> userStore,
    SettingsResult<UserSettings> userSettings,
    DiagnosticLog log)
    : INotifyPropertyChanged
{
    private SettingsResult<UserSettings> user = userSettings;
    private AgentState? state;
    private string connection = "Agent wird gesucht …";

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool CanChangeAutostart => installed && user.CanSave;
    public bool StartWithWindows => user.Value.StartWithWindows;
    public int RefreshSeconds => user.Value.RefreshSeconds;
    public bool CanChangeMachineSettings => state?.CanChangeSettings == true;
    public bool AllowNewJobs => state?.Settings.ComputePolicy.AllowNewJobs == true;
    public string Connection => connection;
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

    public async Task RefreshAsync(CancellationToken cancellationToken) =>
        Apply(await agent.GetStateAsync(cancellationToken));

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
