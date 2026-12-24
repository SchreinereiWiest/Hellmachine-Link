using Hellmachine.Link.Core.Contracts;

namespace Hellmachine.Link.Core.Settings;

public static class SettingsSchema
{
    public const int Current = 1;
}

public sealed record MachineSettings(int SchemaVersion, ComputePolicy ComputePolicy)
{
    public static MachineSettings Defaults { get; } = new(SettingsSchema.Current, new ComputePolicy(false));
}

public sealed record UserSettings(int SchemaVersion, bool StartWithWindows, int RefreshSeconds)
{
    public static UserSettings Defaults { get; } = new(SettingsSchema.Current, false, 5);
}

public enum SettingsState
{
    Loaded,
    Defaults,
    Migrated,
    Invalid,
    UnsupportedVersion,
    Unreadable,
}

public sealed record SettingsResult<T>(T Value, SettingsState State)
{
    public bool CanSave => State is SettingsState.Loaded or SettingsState.Defaults or SettingsState.Migrated;
}
