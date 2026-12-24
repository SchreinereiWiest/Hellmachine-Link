using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Core.Workspaces;

public static class WorkspaceValidation
{
    public static bool IsId(string id) =>
        id.Length is >= 1 and <= 48 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static bool IsValid(WorkspaceSettings settings)
    {
        if (settings.SchemaVersion != SettingsSchema.Current || settings.Workspaces.Count is < 1 or > 16)
        {
            return false;
        }

        return settings.Workspaces.All(IsValid) &&
            settings.Workspaces.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() == settings.Workspaces.Count &&
            settings.Workspaces.Any(p => p.Id == settings.ActiveId);
    }

    public static string? TargetError(AppDefinition app) => app.Kind switch
    {
        AppKind.Executable => FileError(app.Target, ".exe"),
        AppKind.Shortcut => FileError(app.Target, ".lnk"),
        AppKind.AppId when !IsPackagedId(app.Target) => "App-ID im Format Paketfamilie!App angeben.",
        AppKind.Https when !Uri.TryCreate(app.Target, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) =>
            "Eine HTTPS-Adresse ohne Anmeldedaten angeben.",
        _ => null,
    };

    private static bool IsValid(Workspace? profile) =>
        profile is not null && IsId(profile.Id) && ValidName(profile.Name) && profile.Icon.Length <= 8 &&
        profile.MonitorId.Length <= 64 && (profile.ComputePolicyId is null || IsId(profile.ComputePolicyId)) &&
        profile.Topbar.Height is >= 36 and <= 96 && profile.Dock.HideDelayMs is >= 150 and <= 10000 &&
        profile.Apps.Count <= 32 && profile.Apps.All(IsValid) &&
        profile.Apps.Select(app => app.Id).Distinct(StringComparer.Ordinal).Count() == profile.Apps.Count;

    private static bool IsValid(AppDefinition? app) =>
        app is not null && IsId(app.Id) && ValidName(app.Name) && app.Icon.Length <= 8 && Enum.IsDefined(app.Kind) &&
        app.Target.Length <= 1024 && !app.Target.Any(char.IsControl) &&
        app.Arguments.Count <= 24 && app.Arguments.All(arg => arg is not null && arg.Length <= 512 && !arg.Contains('\0')) &&
        (app.Placement is null || (app.Placement.MonitorId.Length <= 64 && app.Placement.LeftPercent is >= 0 and <= 99 &&
            app.Placement.WidthPercent is >= 1 and <= 100 && app.Placement.LeftPercent + app.Placement.WidthPercent <= 100 &&
            app.Placement.TopPercent is >= 0 and <= 99 && app.Placement.HeightPercent is >= 1 and <= 100 &&
            app.Placement.TopPercent + app.Placement.HeightPercent <= 100));

    private static bool ValidName(string name) =>
        name.Length is >= 1 and <= 64 && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);

    private static bool IsPackagedId(string target)
    {
        var parts = target.Split('!');
        return parts.Length == 2 && parts.All(part => part.Length > 0 &&
            part.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'));
    }

    private static string? FileError(string path, string extension) =>
        path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' &&
        path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && !path[2..].Contains(':')
            ? null : $"Einen lokalen absoluten {extension}-Pfad angeben.";
}
