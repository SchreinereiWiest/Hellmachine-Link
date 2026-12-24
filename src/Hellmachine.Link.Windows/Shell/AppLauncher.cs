using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Windows.Shell;

public enum AppActivity { Unknown, Running, Active }

public enum LaunchResult { Started, Focused, FocusDenied, NoMainWindow, ConfigureTarget, MissingTarget, RequiresNormalSession, Failed }

[SupportedOSPlatform("windows")]
public static class AppLauncher
{
    public static IReadOnlyDictionary<string, AppActivity> Inspect(IReadOnlyList<AppDefinition> apps)
    {
        var windows = SessionWindows.Capture();
        var foreground = SessionWindows.Foreground;
        var activity = new Dictionary<string, AppActivity>();
        foreach (var app in apps)
        {
            if (Resolve(app) is not { } target) { continue; }
            var window = FindWindow(windows, app.Kind, target, foreground);
            if (window is not null)
            {
                activity[app.Id] = window.Handle == foreground ? AppActivity.Active : AppActivity.Running;
            }
        }

        return activity;
    }

    public static LaunchResult Open(AppDefinition app) => Open(app, false, out _);

    public static async Task<(LaunchResult Launch, PlacementResult? Placement)> OpenAndArrangeAsync(
        AppDefinition app, MonitorRule rule, Func<string, WindowBounds?> workArea, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = Open(app, true, out var foreground);
        if (result is not (LaunchResult.Focused or LaunchResult.Started) || foreground is null)
        {
            return (result, null);
        }

        var manager = new WindowManager(new WindowsWindowPlacement(foreground, workArea), TimeProvider.System);
        return (result, await manager.ArrangeAsync(rule, TimeSpan.FromSeconds(5), token).ConfigureAwait(false));
    }

    private static LaunchResult Open(AppDefinition app, bool arrange, out Func<SessionWindow?>? placement)
    {
        placement = null;
        if (WorkspaceValidation.TargetError(app) is not null) { return LaunchResult.ConfigureTarget; }
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            return LaunchResult.RequiresNormalSession;
        }

        try
        {
            var target = Resolve(app);
            if (target is null) { return LaunchResult.MissingTarget; }

            var before = target.Executable is not null || target.AppId is not null ? SessionWindows.Capture() : [];
            if (before.Count > 0)
            {
                var foreground = SessionWindows.Foreground;
                var match = FindWindow(before, app.Kind, target, foreground);
                if (match is not null)
                {
                    if (arrange)
                    {
                        placement = () => FindForeground(app.Kind, target,
                            candidate => candidate.Handle == match.Handle && candidate.ProcessId == match.ProcessId);
                    }

                    return SessionWindows.Focus(match) ? LaunchResult.Focused : LaunchResult.FocusDenied;
                }
            }

            if (target.Executable is { } exe && !IsExplorer(app.Kind, target) && SessionWindows.HasProcess(exe))
            {
                return LaunchResult.NoMainWindow;
            }

            int? startedProcess;
            if (target.AppId is { } appId)
            {
                startedProcess = ActivateApp(appId);
            }
            else
            {
                var start = target.Executable is { } path
                    ? new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false }
                    : new ProcessStartInfo(new Uri(app.Target).AbsoluteUri) { UseShellExecute = true, Verb = "open" };
                if (app.Kind == AppKind.Shortcut)
                {
                    start.Arguments = target.ShortcutArguments;
                }
                else if (app.Kind == AppKind.Executable)
                {
                    foreach (var argument in app.Arguments) { start.ArgumentList.Add(argument); }
                }

                using var process = Process.Start(start);
                startedProcess = process?.Id;
            }

            if (arrange && (target.Executable is not null || target.AppId is not null))
            {
                placement = () => FindForeground(app.Kind, target, candidate => IsExplorer(app.Kind, target)
                    ? before.All(old => old.Handle != candidate.Handle)
                    : candidate.ProcessId == startedProcess);
            }

            return LaunchResult.Started;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 740)
        {
            return LaunchResult.RequiresNormalSession;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or COMException or UnauthorizedAccessException)
        {
            return LaunchResult.Failed;
        }
    }

    private static SessionWindow? FindForeground(AppKind kind, Target target, Func<SessionWindow, bool> matchesLaunch)
    {
        var foreground = SessionWindows.Foreground;
        var window = FindWindow(SessionWindows.Capture(), kind, target, foreground);
        return window is not null && window.Handle == foreground && matchesLaunch(window) ? window : null;
    }

    private static SessionWindow? FindWindow(IEnumerable<SessionWindow> windows, AppKind kind, Target target, nint foreground)
    {
        bool Matches(SessionWindow window) =>
            (target.AppId is not null
                ? string.Equals(window.AppId, target.AppId, StringComparison.OrdinalIgnoreCase)
                : target.Executable is not null && string.Equals(window.Executable, target.Executable, StringComparison.OrdinalIgnoreCase)) &&
            (!IsExplorer(kind, target) || window.ClassName is "CabinetWClass" or "ExploreWClass");

        SessionWindow? first = null;
        foreach (var window in windows)
        {
            if (!Matches(window)) { continue; }
            if (window.Handle == foreground) { return window; }
            first ??= window;
        }
        return first;
    }

    private static bool IsExplorer(AppKind kind, Target target) =>
        kind == AppKind.Explorer ||
        string.Equals(Path.GetFileName(target.Executable), "explorer.exe", StringComparison.OrdinalIgnoreCase);

    private static Target? Resolve(AppDefinition app)
    {
        if (WorkspaceValidation.TargetError(app) is not null) { return null; }

        try
        {
            return app.Kind switch
            {
                AppKind.Executable => ExistingExe(app.Target),
                AppKind.Explorer => ExistingExe(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")),
                AppKind.Shortcut => ResolveShortcut(app),
                AppKind.AppId => new(null, app.Target, ""),
                AppKind.Https => new(null, null, ""),
                _ => null,
            };
        }
        catch (Exception exception) when (exception is COMException or IOException or ArgumentException or
            UnauthorizedAccessException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
    }

    private static Target? ExistingExe(string path) =>
        File.Exists(path) ? new(Path.GetFullPath(path), null, "") : null;

    private static Target? ResolveShortcut(AppDefinition app)
    {
        if (!File.Exists(app.Target)) { return null; }
        var type = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic? shortcut = null;
        try
        {
            // Read the target and use CreateProcess. Shell-link elevation flags are never applied.
            shortcut = shell.CreateShortcut(app.Target);
            var path = Environment.ExpandEnvironmentVariables((string)shortcut.TargetPath);
            var exe = app with { Kind = AppKind.Executable, Target = path };
            return WorkspaceValidation.TargetError(exe) is null && ExistingExe(path) is { } target
                ? target with { ShortcutArguments = (string)shortcut.Arguments }
                : null;
        }
        finally
        {
            if (shortcut is not null) { Marshal.ReleaseComObject((object)shortcut); }
            Marshal.ReleaseComObject((object)shell);
        }
    }

    private static int ActivateApp(string appId)
    {
        var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"), true)!;
        var manager = (IAppActivationManager)Activator.CreateInstance(type)!;
        try
        {
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(appId, null, 0, out var processId));
            return (int)processId;
        }
        finally
        {
            Marshal.ReleaseComObject(manager);
        }
    }

    private sealed record Target(string? Executable, string? AppId, string ShortcutArguments);

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAppActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, uint options, out uint processId);
    }
}
