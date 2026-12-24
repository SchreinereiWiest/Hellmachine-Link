using System.Text.Json;

namespace Hellmachine.Link.Core.Diagnostics;

public enum DiagnosticEvent
{
    AgentStarted = 1,
    AgentStopped,
    AgentFailed,
    SettingsInvalid,
    SettingsMigrated,
    SettingsSaved,
    SettingsSaveFailed,
    RequestRejected,
    DesktopStarted,
    DesktopFailed,
    WorkspaceChanged,
}

public sealed class DiagnosticLog
{
    private const long DefaultMaxBytes = 1024 * 1024;
    private readonly Lock writeLock = new();
    private readonly string path;
    private readonly long maxBytes;
    private readonly Action<DiagnosticEvent>? eventSink;

    public DiagnosticLog(string path, Action<DiagnosticEvent>? eventSink = null, long maxBytes = DefaultMaxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);
        this.path = path;
        this.eventSink = eventSink;
        this.maxBytes = maxBytes;
    }

    // Only fixed event codes enter the log. Payloads, identities, paths and exception text have no log field.
    public void Write(DiagnosticEvent eventCode)
    {
        if (!Enum.IsDefined(eventCode))
        {
            return;
        }

        lock (writeLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length >= maxBytes)
                {
                    if (File.Exists(path + ".1"))
                    {
                        File.Move(path + ".1", path + ".2", overwrite: true);
                    }

                    File.Move(path, path + ".1", overwrite: true);
                }

                var line = JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, code = eventCode.ToString() });
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // File logging must not stop the caller.
            }

            eventSink?.Invoke(eventCode);
        }
    }
}
