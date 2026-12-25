using System.Text.Json;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Core.Settings;

public static class LinkSettings
{
    public static JsonSettingsStore<WorkspaceSettings> Workspaces(string path) =>
        new(path, WorkspaceDefaults.Create(), WorkspaceValidation.IsValid,
            _ => throw new JsonException("Workspace profiles start at schema 1."));

    public static JsonSettingsStore<MachineSettings> Machine(string path) =>
        new(path, MachineSettings.Defaults, IsValid,
            json => new(SettingsSchema.Current, new ComputePolicy(json.Deserialize<MachineV0>(LinkJson.Options)!.AllowNewJobs)));

    public static JsonSettingsStore<UserSettings> User(string path) =>
        new(path, UserSettings.Defaults, IsValid,
            json => UserSettings.Defaults with { StartWithWindows = json.Deserialize<UserV0>(LinkJson.Options)!.StartWithWindows });

    public static bool IsValid(MachineSettings settings) =>
        settings.SchemaVersion == SettingsSchema.Current && settings.ComputePolicy is not null &&
        (settings.Monitoring is null || IsValid(settings.Monitoring)) &&
        (settings.Compute is null || ComputeValidation.IsValid(settings.Compute));

    public static bool IsValid(MonitoringOptions options) =>
        options.IntervalSeconds is >= 5 and <= 120 &&
        AdapterIdIsValid(options.ManagementAdapterId) && AdapterIdIsValid(options.ServerAdapterId) &&
        (options.ManagementAdapterId.Length == 0 || !options.ManagementAdapterId.Equals(
            options.ServerAdapterId, StringComparison.OrdinalIgnoreCase)) &&
        (options.Targets is null || options.Targets.Count <= 6 && options.Targets.All(NetworkTarget.IsValid) &&
            options.Targets.Select(target => target.Id).Distinct(StringComparer.Ordinal).Count() == options.Targets.Count);

    private static bool AdapterIdIsValid(string id) =>
        id.Length <= 100 && !id.Any(char.IsControl);

    public static bool IsValid(UserSettings settings) =>
        settings.SchemaVersion == SettingsSchema.Current && settings.RefreshSeconds is >= 2 and <= 60;

    private sealed record MachineV0(int SchemaVersion, bool AllowNewJobs);
    private sealed record UserV0(int SchemaVersion, bool StartWithWindows);
}
