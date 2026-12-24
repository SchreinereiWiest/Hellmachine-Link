using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Desktop.Workspaces;

internal abstract class NamedDraft(string id, string name, string icon) : INotifyPropertyChanged
{
    private string label = name;
    public string Id { get; } = id;
    public string Icon { get; set; } = icon;
    public string Name
    {
        get => label;
        set
        {
            label = value;
            Notify(nameof(Name));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Notify(string property) => PropertyChanged?.Invoke(this, new(property));
}

internal sealed class ProfileDraft(Workspace profile, bool active)
    : NamedDraft(profile.Id, profile.Name, profile.Icon)
{
    public ObservableCollection<AppDraft> Apps { get; } = new(profile.Apps.Select(app => new AppDraft(app)));
    public string MonitorId { get; set; } = profile.MonitorId;
    public string ComputePolicyId { get; set; } = profile.ComputePolicyId ?? "";
    public string Height { get; set; } = profile.Topbar.Height.ToString(CultureInfo.InvariantCulture);
    public bool ReserveEdge { get; set; } = profile.Topbar.ReserveEdge;
    public bool DockEnabled { get; set; } = profile.Dock.Enabled;
    public bool AutoHide { get; set; } = profile.Dock.AutoHide;
    public bool Hidden { get; set; } = profile.Dock.Hidden;
    public string HideDelay { get; set; } = profile.Dock.HideDelayMs.ToString(CultureInfo.InvariantCulture);
    public bool IsActive { get; set; } = active;

    public Workspace Build() => new(Id, Name.Trim(), Icon.Trim(), MonitorId.Trim(),
        new(DockEnabled, AutoHide, Parse(HideDelay), Hidden), new(Parse(Height), ReserveEdge),
        string.IsNullOrWhiteSpace(ComputePolicyId) ? null : ComputePolicyId.Trim(), Apps.Select(app => app.Build()).ToArray());

    internal static int Parse(string value) => int.TryParse(value, CultureInfo.InvariantCulture, out var number) ? number : -1;
}

internal sealed class AppDraft(AppDefinition app) : NamedDraft(app.Id, app.Name, app.Icon)
{
    private AppKind activeKind = app.Kind;
    private string target = app.Target;

    public AppKind Kind
    {
        get => activeKind;
        set { activeKind = value; Notify(nameof(TargetInfo)); }
    }

    public string Target
    {
        get => target;
        set { target = value; Notify(nameof(TargetInfo)); }
    }

    public string TargetInfo => WorkspaceValidation.TargetError(Build()) ?? "";
    public bool Pinned { get; set; } = app.Pinned;
    public string Arguments { get; set; } = string.Join(Environment.NewLine, app.Arguments);
    public bool HasPlacement { get; set; } = app.Placement is not null;
    public string LayoutMonitor { get; set; } = app.Placement?.MonitorId ?? "";
    public string Left { get; set; } = (app.Placement?.LeftPercent ?? 0).ToString(CultureInfo.InvariantCulture);
    public string Width { get; set; } = (app.Placement?.WidthPercent ?? 100).ToString(CultureInfo.InvariantCulture);
    public string Top { get; set; } = (app.Placement?.TopPercent ?? 0).ToString(CultureInfo.InvariantCulture);
    public string Height { get; set; } = (app.Placement?.HeightPercent ?? 100).ToString(CultureInfo.InvariantCulture);

    public AppDefinition Build() => new(Id, Name.Trim(), Icon.Trim(), Kind, Target.Trim(),
        Arguments.Length == 0 ? [] : Arguments.ReplaceLineEndings("\n").Split('\n'),
        Pinned, HasPlacement ? new(LayoutMonitor.Trim(), ProfileDraft.Parse(Left), ProfileDraft.Parse(Width),
            ProfileDraft.Parse(Top), ProfileDraft.Parse(Height)) : null);
}
