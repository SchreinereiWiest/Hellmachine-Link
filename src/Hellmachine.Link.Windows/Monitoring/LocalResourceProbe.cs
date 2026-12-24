using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Hellmachine.Link.Core.Monitoring;
using Microsoft.Win32.SafeHandles;

namespace Hellmachine.Link.Windows.Monitoring;

[SupportedOSPlatform("windows")]
public sealed partial class LocalResourceProbe : IResourceProbe
{
    public async Task<ProbeState> CheckAsync(ResourceTarget target, CancellationToken token)
    {
        if (!NetworkTarget.IsValid(target)) { return ProbeState.InvalidTarget; }
        var host = target.Address;
        if (target.Kind == ResourceKind.Smb && !NetworkTarget.TrySmbHost(target.Address, out host))
        {
            return ProbeState.InvalidTarget;
        }

        IPAddress[] addresses;
        try { addresses = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false); }
        catch (SocketException) { return ProbeState.Unreachable; }
        if (addresses.Length == 0) { return ProbeState.Unreachable; }
        if (addresses.Any(address => !NetworkTarget.IsLocal(address))) { return ProbeState.InvalidTarget; }

        if (target.Kind == ResourceKind.Smb)
        {
            return CheckShare(target.Address, token);
        }

        foreach (var address in addresses.Take(4))
        {
            using var socket = new TcpClient(address.AddressFamily);
            try
            {
                await socket.ConnectAsync(address, target.Port!.Value, token).ConfigureAwait(false);
                return ProbeState.Reachable;
            }
            catch (SocketException) { }
        }

        return ProbeState.Unreachable;
    }

    private static ProbeState CheckShare(string unc, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var thread = OpenThread(1, false, GetCurrentThreadId());
        using var cancel = token.Register(() =>
        {
            if (!thread.IsInvalid) { CancelSynchronousIo(thread); }
        });
        token.ThrowIfCancellationRequested();

        // Open the configured directory for attributes only. No enumeration, credentials or drive mapping.
        using var share = CreateFile(unc, 0x80, 7, 0, 3, 0x02000000, 0);
        var error = Marshal.GetLastPInvokeError();
        token.ThrowIfCancellationRequested();
        return !share.IsInvalid ? ProbeState.Reachable : error switch
        {
            5 or 65 or 86 or 1219 or 1326 or 1385 => ProbeState.AccessDenied,
            121 or 1460 => ProbeState.Timeout,
            _ => ProbeState.Unreachable,
        };
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll")]
    private static partial SafeFileHandle OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint id);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CancelSynchronousIo(SafeFileHandle thread);
}
