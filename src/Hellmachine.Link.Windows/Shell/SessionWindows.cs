using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Hellmachine.Link.Windows.Shell;

internal sealed record SessionWindow(nint Handle, int ProcessId, string ClassName, string? Executable, string? AppId);

[SupportedOSPlatform("windows")]
internal static partial class SessionWindows
{
    public static List<SessionWindow> Capture()
    {
        var result = new List<SessionWindow>();
        var processes = new Dictionary<int, (string? Executable, string? AppId)>();
        using var current = Process.GetCurrentProcess();
        var session = current.SessionId;
        EnumWindows((window, _) =>
        {
            if (!IsSuitable(window)) { return true; }
            GetWindowThreadProcessId(window, out var processId);
            if (processId == 0 || processId == Environment.ProcessId) { return true; }
            var id = (int)processId;
            if (!processes.TryGetValue(id, out var processInfo))
            {
                processInfo = ReadProcess(id, session);
                processes.Add(id, processInfo);
            }

            var className = ReadClassName(window);
            if ((processInfo.Executable is not null || processInfo.AppId is not null) &&
                className is not (null or "#32770"))
            {
                result.Add(new(window, id, className, processInfo.Executable, processInfo.AppId));
            }
            return true;
        }, 0);
        return result;
    }

    public static nint Foreground => GetForegroundWindow();

    public static bool HasProcess(string executable)
    {
        using var current = Process.GetCurrentProcess();
        var session = current.SessionId;
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        try
        {
            return processes.Any(process => string.Equals(ReadProcess(process.Id, session).Item1,
                executable, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            foreach (var process in processes) { process.Dispose(); }
        }
    }

    public static bool Focus(SessionWindow candidate)
    {
        if (!IsSuitable(candidate.Handle)) { return false; }
        GetWindowThreadProcessId(candidate.Handle, out var processId);
        if (processId != candidate.ProcessId) { return false; }
        if (candidate.Handle == Foreground) { return true; }
        if (IsIconic(candidate.Handle)) { ShowWindowAsync(candidate.Handle, 9); }
        return SetForegroundWindow(candidate.Handle);
    }

    private static bool IsSuitable(nint window) =>
        IsWindowVisible(window) && IsWindowEnabled(window) && GetWindow(window, 4) == 0 &&
        (GetWindowLong(window, -20) & 0x80) == 0 &&
        (DwmGetWindowAttribute(window, 14, out var cloaked, sizeof(int)) != 0 || cloaked == 0);

    private static unsafe string? ReadClassName(nint window)
    {
        const int Capacity = 128;
        var buffer = stackalloc char[Capacity];
        var length = GetClassName(window, buffer, Capacity);
        return length > 0 ? new string(buffer, 0, length) : null;
    }

    private static unsafe (string?, string?) ReadProcess(int id, int session)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            if (process.SessionId != session) { return default; }
            using var handle = OpenProcess(0x1000, false, id);
            if (handle.IsInvalid) { return default; }

            const int Capacity = 1024;
            var buffer = stackalloc char[Capacity];
            var length = Capacity;
            var executable = QueryFullProcessImageName(handle, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
            length = Capacity;
            var appId = GetApplicationUserModelId(handle, ref length, buffer) == 0 ? new string(buffer) : null;
            return (executable, appId);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or Win32Exception)
        {
            return default;
        }
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindow(nint window, nint parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(EnumWindow callback, nint parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowEnabled(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static partial int GetWindowLong(nint window, int index);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindowAsync(nint window, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);

    [LibraryImport("kernel32.dll")]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(nint window, char* className, int size);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, char* file, ref int length);

    [LibraryImport("kernel32.dll")]
    private static unsafe partial int GetApplicationUserModelId(SafeProcessHandle process, ref int length, char* appId);
}
