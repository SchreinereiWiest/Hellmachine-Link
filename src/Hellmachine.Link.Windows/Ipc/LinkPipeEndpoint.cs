using System.IO.Pipes;
using Hellmachine.Link.Core.Ipc;

namespace Hellmachine.Link.Windows.Ipc;

public sealed class LinkPipeEndpoint(bool installed)
{
    public AgentPipeClient CreateClient(TimeSpan timeout)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsPipeEndpoint.CreateClient(installed, timeout);
        }

        return new AgentPipeClient(
            () => new NamedPipeClientStream(".", UnixPipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly),
            _ => true,
            timeout);
    }

    public NamedPipeServerStream Listen()
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsPipeEndpoint.Listen(installed);
        }

        return new NamedPipeServerStream(UnixPipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
    }

    public PeerAccess IdentifyClient(NamedPipeServerStream pipe)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsPipeEndpoint.IdentifyClient(pipe, installed);
        }

        // CurrentUserOnly checks the peer's OS identity on the development socket.
        return new(true, true);
    }

    private static string UnixPipeName => $"Hellmachine.Link.Dev.{Environment.UserName}";
}
