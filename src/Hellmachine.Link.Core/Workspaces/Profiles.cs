using Hellmachine.Link.Core.Settings;
using System.Text.Json.Serialization;

namespace Hellmachine.Link.Core.Workspaces;

public enum AppKind { Executable, Shortcut, AppId, Https, Explorer, Dashboard, Settings, Compute }

public sealed record MonitorRule(string MonitorId, int LeftPercent, int WidthPercent,
    int TopPercent = 0, int HeightPercent = 100);

public sealed record AppDefinition(string Id, string Name, string Icon, AppKind Kind, string Target,
    IReadOnlyList<string> Arguments, bool Pinned, MonitorRule? Placement);

public sealed record DockOptions(bool Enabled, bool AutoHide, int HideDelayMs, bool Hidden)
{
    public static DockOptions Defaults { get; } = new(true, true, 750, false);
}

public sealed record TopbarOptions(int Height, bool ReserveEdge)
{
    public static TopbarOptions Defaults { get; } = new(48, false);
}

public sealed record Workspace(string Id, string Name, string Icon, string MonitorId,
    DockOptions Dock, TopbarOptions Topbar, string? ComputePolicyId, IReadOnlyList<AppDefinition> Apps);

public sealed record WorkspaceSettings(int SchemaVersion, string ActiveId, IReadOnlyList<Workspace> Workspaces);

public sealed record WorkspaceChanged(string WorkspaceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PolicyId = null);

public static class WorkspaceDefaults
{
    public static WorkspaceSettings Create() => new(SettingsSchema.Current, "cad", [
        Profile("cad", "CAD", "◇", [
            App("palette", "Palette CAD", "◇") with { Placement = new("", 25, 75) },
            App("explorer", "Explorer", "▣", AppKind.Explorer) with { Placement = new("", 0, 25) },
            App("photos", "Fotos", "▧", AppKind.AppId), App("cp", "CP", "CP", AppKind.Https),
            App("design", "Design Suite", "DS", AppKind.Https),
        ]),
        Profile("office", "Office", "▤", [
            App("datev", "DATEV", "DV"), App("cp", "CP", "CP", AppKind.Https), App("explorer", "Explorer", "▣", AppKind.Explorer),
            App("mail", "Mail", "✉", AppKind.AppId), App("excel", "Excel", "X"),
        ]),
        Profile("development", "Development", "⌘", [
            App("vscode", "VS Code", "‹›"), App("terminal", "Terminal", ">_", AppKind.AppId), App("firefox", "Firefox", "FF"),
            App("dashboard", "Link Dashboard", "◫", AppKind.Dashboard), App("settings", "Link Einstellungen", "⚙", AppKind.Settings),
            App("compute", "Compute", "◈", AppKind.Compute),
        ]),
        Profile("gaming", "Gaming", "✦", [
            App("steam", "Steam", "ST"), App("discord", "Discord", "DC"), App("steelseries", "SteelSeries GG", "GG"),
            App("tidal", "Tidal", "◈", AppKind.AppId),
        ]),
    ]);

    public static Workspace Profile(string id, string name, string icon, IReadOnlyList<AppDefinition> apps) =>
        new(id, name, icon, "", DockOptions.Defaults, TopbarOptions.Defaults, null, apps);

    public static AppDefinition App(string id, string name, string icon, AppKind kind = AppKind.Executable) =>
        new(id, name, icon, kind, "", [], false, null);
}
