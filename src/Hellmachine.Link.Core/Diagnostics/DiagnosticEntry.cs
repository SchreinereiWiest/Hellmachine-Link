using System.Text.Json;
using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Core.Diagnostics;

public enum DiagnosticComponent { Agent, Desktop }
public enum DiagnosticLevel { Information, Warning, Error }

public sealed record DiagnosticEntry(DateTimeOffset Utc, DiagnosticComponent Component, DiagnosticEvent Code)
{
    public DiagnosticLevel Level => Code switch
    {
        DiagnosticEvent.AgentFailed or DiagnosticEvent.DesktopFailed => DiagnosticLevel.Error,
        DiagnosticEvent.SettingsInvalid or DiagnosticEvent.SettingsSaveFailed or DiagnosticEvent.RequestRejected or
            DiagnosticEvent.ComputeJobRejected =>
            DiagnosticLevel.Warning,
        _ => DiagnosticLevel.Information,
    };
}

public static class DiagnosticExport
{
    private static readonly JsonSerializerOptions Options = new(LinkJson.Options) { WriteIndented = true };

    public static byte[] Serialize(IEnumerable<DiagnosticEntry> entries) =>
        JsonSerializer.SerializeToUtf8Bytes(entries.Where(entry => Enum.IsDefined(entry.Code) &&
            Enum.IsDefined(entry.Component)).ToArray(), Options);
}
