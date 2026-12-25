using System.Text.Json;
using System.Text;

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
    HarnessCredentialStored,
    ComputeJobAcknowledged,
    ComputeJobRejected,
    ComputeJobCancellationRequested,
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

    public async Task<IReadOnlyList<DiagnosticEntry>> ReadRecentAsync(DiagnosticComponent component, CancellationToken token)
    {
        const int TailBytes = 32 * 1024;
        var buffer = new byte[TailBytes];
        List<DiagnosticEntry> recent = [];
        foreach (var file in new[] { path, path + ".1", path + ".2" })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
                stream.Position = Math.Max(0, stream.Length - TailBytes);
                var partialFirstLine = stream.Position != 0;
                var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
                var lines = Encoding.UTF8.GetString(buffer, 0, length).Split('\n');
                for (var index = lines.Length - 1; index >= (partialFirstLine ? 1 : 0) && recent.Count < 60; index--)
                {
                    if (Parse(lines[index], component) is { } entry) { recent.Add(entry); }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The file can disappear during rotation.
            }

            if (recent.Count >= 60) { break; }
        }

        return recent.OrderByDescending(entry => entry.Utc).ToArray();
    }

    private static DiagnosticEntry? Parse(string line, DiagnosticComponent component)
    {
        if (line.Length is 0 or > 2048) { return null; }
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("code", out var code) ||
                code.ValueKind != JsonValueKind.String || !Enum.TryParse<DiagnosticEvent>(code.GetString(), out var parsed) ||
                !Enum.IsDefined(parsed) || code.GetString() != parsed.ToString() ||
                !root.TryGetProperty("utc", out var utc) || utc.ValueKind != JsonValueKind.String ||
                !utc.TryGetDateTimeOffset(out var timestamp))
            {
                return null;
            }

            return new(timestamp.ToUniversalTime(), component, parsed);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
