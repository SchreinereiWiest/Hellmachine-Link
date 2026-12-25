using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Settings;
using Microsoft.Win32.SafeHandles;

namespace Hellmachine.Link.Windows.Ipc;

[SupportedOSPlatform("windows")]
internal static partial class WindowsPipeEndpoint
{
    private const PipeAccessRights ClientRights = PipeAccessRights.ReadData | PipeAccessRights.WriteData |
        PipeAccessRights.ReadAttributes | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize;

    private static readonly SecurityIdentifier Network = new(WellKnownSidType.NetworkSid, null);
    private static readonly SecurityIdentifier Interactive = new(WellKnownSidType.InteractiveSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemUser = new(WellKnownSidType.LocalSystemSid, null);

    public static AgentPipeClient CreateClient(bool installed, TimeSpan timeout)
    {
        var name = PipeName(installed);
        return new AgentPipeClient(
            () => new NamedPipeClientStream(".", name, ClientRights, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification, HandleInheritability.None),
            pipe => ServerOwnerMatches(pipe, installed),
            timeout);
    }

    public static NamedPipeServerStream Listen(bool installed)
    {
        var owner = CurrentUser();
        if (installed && owner != ServiceUser())
        {
            throw new UnauthorizedAccessException("Unexpected service identity.");
        }

        var security = new PipeSecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new(Network, PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new(owner, PipeAccessRights.FullControl, AccessControlType.Allow));

        if (installed)
        {
            security.AddAccessRule(new(Interactive, ClientRights, AccessControlType.Allow));
            security.AddAccessRule(new(Administrators, ClientRights, AccessControlType.Allow));
            security.AddAccessRule(new(SystemUser, ClientRights, AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(PipeName(installed), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            0, 0, security);
    }

    public static PeerAccess IdentifyClient(NamedPipeServerStream pipe, bool installed)
    {
        var serverUser = CurrentUser();
        PeerAccess access = default;

        try
        {
            pipe.RunAsClient(() =>
            {
                using var identity = WindowsIdentity.GetCurrent(ifImpersonating: true);
                if (identity?.User is not { } user || identity.IsAnonymous)
                {
                    return;
                }

                var principal = new WindowsPrincipal(identity);
                if (principal.IsInRole(Network))
                {
                    return;
                }

                if (!installed)
                {
                    access = user == serverUser ? new(true, true) : default;
                    return;
                }

                var canWrite = user == SystemUser || principal.IsInRole(Administrators);
                access = new(canWrite || principal.IsInRole(Interactive), canWrite);
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return default;
        }

        return access.CanRead && GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var session)
            ? access with { SessionId = session } : access;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);

    private static bool ServerOwnerMatches(NamedPipeClientStream pipe, bool installed)
    {
        try
        {
            var expected = installed ? ServiceUser() : CurrentUser();
            return pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner &&
                owner == expected;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            IdentityNotMappedException or SecurityException)
        {
            return false;
        }
    }

    private static SecurityIdentifier ServiceUser() =>
        (SecurityIdentifier)new NTAccount("NT SERVICE", LinkPaths.ServiceName).Translate(typeof(SecurityIdentifier));

    private static SecurityIdentifier CurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new UnauthorizedAccessException("The pipe requires an identified user.");
    }

    private static string PipeName(bool installed) => installed
        ? "Hellmachine.Link.Agent"
        : $"Hellmachine.Link.Dev.{CurrentUser().Value}";
}
