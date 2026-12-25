using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Hellmachine.Link.Core.Computing;

namespace Hellmachine.Link.Windows.Computing;

[SupportedOSPlatform("windows")]
public sealed partial class WindowsPresence : IPresenceSource
{
    public unsafe Presence Read()
    {
        var console = WTSGetActiveConsoleSessionId();
        if (!WTSEnumerateSessions(0, 0, 1, out var pointer, out var count)) { return Presence.Unknown; }

        try
        {
            if (count is <= 0 or > 128 || pointer == 0) { return Presence.Unknown; }
            var candidates = new List<Presence>();
            var consoleObserved = false;
            var sessions = new ReadOnlySpan<SessionEntry>((void*)pointer, count);
            var utc = DateTimeOffset.UtcNow;
            foreach (var session in sessions)
            {
                // Session 0 is reserved for services. Listen/down/reset/init entries are not interactive.
                if (session.Id == 0 || session.State >= 6) { continue; }
                if (!Query(session.Id, utc, out var observation)) { return Presence.Unknown; }
                consoleObserved |= session.Id == console;
                if (observation.State != PresenceState.SignedOut) { candidates.Add(observation); }
            }

            if (candidates.Count > 1) { return new(PresenceState.MultipleSessions, null, null, utc); }
            if (candidates.Count == 1) { return candidates[0]; }

            // Do not infer a logged-out host from a missing console entry or an inaccessible WTS query.
            return consoleObserved ? new(PresenceState.SignedOut, null, null, utc) : Presence.Unknown;
        }
        finally { WTSFreeMemory(pointer); }
    }

    private static unsafe bool Query(uint id, DateTimeOffset utc, out Presence presence)
    {
        presence = Presence.Unknown;
        if (!WTSQuerySessionInformation(0, id, 25, out var pointer, out var size)) { return false; }
        try
        {
            if (pointer == 0 || size < sizeof(ExtendedInfo)) { return false; }
            var info = (ExtendedInfo*)pointer;
            if (info->Level != 1 || info->Session.Id != id) { return false; }
            if (info->Session.LogonTime == 0)
            {
                presence = new(PresenceState.SignedOut, null, null, utc);
                return true;
            }

            var state = info->Session.State == 4 ? PresenceState.Disconnected : info->Session.State != 0
                ? PresenceState.Unknown : info->Session.Flags switch
                {
                    0 => PresenceState.Locked,
                    1 => PresenceState.SignedIn,
                    _ => PresenceState.Unknown,
                };
            var idle = info->Session.LastInput > 0 && info->Session.CurrentTime >= info->Session.LastInput
                ? (info->Session.CurrentTime - info->Session.LastInput) / TimeSpan.TicksPerSecond : (long?)null;
            var logon = DateTimeOffset.FromFileTime(info->Session.LogonTime).ToUniversalTime();
            presence = new(state, id, idle, utc, logon);
            return true;
        }
        finally { WTSFreeMemory(pointer); }
    }

    public bool? HasPriorityProcess(uint? sessionId, IReadOnlyList<string> names)
    {
        if (sessionId is null || names.Count == 0) { return false; }
        foreach (var name in names)
        {
            var normalized = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
            Process[] processes;
            try { processes = Process.GetProcessesByName(normalized); }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { return null; }

            try
            {
                foreach (var process in processes)
                {
                    try { if (process.SessionId == sessionId) { return true; } }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { return null; }
                }
            }
            finally
            {
                foreach (var process in processes) { process.Dispose(); }
            }
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SessionEntry { public uint Id; public nint Station; public int State; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedInfo { public uint Level; public SessionInfo Session; }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct SessionInfo
    {
        public uint Id;
        public int State, Flags;
        // These fields are reserved here for native layout. Their contents are never read.
        private fixed char station[33];
        private fixed char username[21];
        private fixed char domain[18];
        public long LogonTime, ConnectTime, DisconnectTime, LastInput, CurrentTime;
        public uint IncomingBytes, OutgoingBytes, IncomingFrames, OutgoingFrames, IncomingCompressed, OutgoingCompressed;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint WTSGetActiveConsoleSessionId();

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSEnumerateSessions(nint server, uint reserved, uint version, out nint sessions, out int count);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQuerySessionInformation(nint server, uint session, int infoClass, out nint buffer, out int bytes);

    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint pointer);
}
