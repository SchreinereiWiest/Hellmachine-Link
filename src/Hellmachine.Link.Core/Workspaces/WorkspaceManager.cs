using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Core.Workspaces;

public sealed class WorkspaceManager(JsonSettingsStore<WorkspaceSettings> store, SettingsResult<WorkspaceSettings> initial)
{
    private SettingsResult<WorkspaceSettings> current = initial;
    private bool saving;

    public WorkspaceSettings Settings => current.Value;
    public Workspace Active => Settings.Workspaces.First(profile => profile.Id == Settings.ActiveId);
    public bool CanSave => current.CanSave;
    public event EventHandler? Changed;
    public event EventHandler<WorkspaceChanged>? WorkspaceChanged;

    public Task<bool> SelectAsync(string id, CancellationToken token) =>
        UpdateAsync(settings => settings with { ActiveId = id }, token);

    public async Task<bool> UpdateAsync(Func<WorkspaceSettings, WorkspaceSettings> change, CancellationToken token)
    {
        if (saving || !CanSave)
        {
            return false;
        }

        saving = true;
        try
        {
            var next = change(Settings);
            var activeId = Settings.ActiveId;
            if (!await store.TrySaveAsync(next, token))
            {
                return false;
            }

            current = new(next, SettingsState.Loaded);
            if (next.ActiveId != activeId)
            {
                WorkspaceChanged?.Invoke(this, new(next.ActiveId));
            }

            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        finally
        {
            saving = false;
        }
    }
}
