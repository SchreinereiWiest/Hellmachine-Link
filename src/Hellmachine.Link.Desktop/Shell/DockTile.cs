using System.ComponentModel;
using Hellmachine.Link.Core.Workspaces;
using Hellmachine.Link.Windows.Shell;

namespace Hellmachine.Link.Desktop.Shell;

internal sealed class DockTile(AppDefinition definition) : INotifyPropertyChanged
{
    private AppActivity activity;
    public AppDefinition App { get; } = definition;
    public string Name => App.Name;
    public string Icon => string.IsNullOrWhiteSpace(App.Icon) ? "◇" : App.Icon;
    public string Marker => WorkspaceValidation.TargetError(App) is not null ? "!"
        : activity switch { AppActivity.Active => "◆", AppActivity.Running => "●", _ => "" };
    public string ToolTip => WorkspaceValidation.TargetError(App) is { } error
        ? $"{App.Name} · {error}" : activity switch
        {
            AppActivity.Active => $"{App.Name} · im Vordergrund",
            AppActivity.Running => $"{App.Name} · läuft",
            _ => App.Name,
        };

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetActivity(AppActivity next)
    {
        if (next == activity) { return; }
        activity = next;
        PropertyChanged?.Invoke(this, new(null));
    }
}
