using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;

namespace NetDock.Engine;

/// <summary>Carries HTTP to an engine behind a named pipe, a Unix socket or a TCP port.</summary>
internal static class EngineTransport
{
    private static readonly TimeSpan PipeAttempt = TimeSpan.FromSeconds(1);

    /// <exception cref="DockerException">The address is not of a supported kind, or a certificate cannot be read.</exception>
    public static HttpMessageHandler CreateHandler(EngineEndpoint endpoint)
    {
        // Every request has its own connection. The engine may close an idle one just when the next request goes out, and then
        // nobody can tell whether it got the request, so sending it again would not be safe.
        var uploads = SingleUseConnections.CreateHandler();
        var others = SingleUseConnections.CreateHandler();
        uploads.ConnectCallback = others.ConnectCallback = GetConnector(endpoint);
        // Only an upload has a body that the engine may refuse halfway.
        uploads.PlaintextStreamFilter = (context, _) => ValueTask.FromResult<Stream>(new UploadConnection(context.PlaintextStream));
        var both = new SeparateUploads(uploads, others);
        return endpoint.Tls is { } tls ? new TlsHandler(both, tls, uploads, others) : both;
    }

    /// <summary>Connects as .NET would by itself, but notices within about two minutes when the other machine is gone. A command or a
    /// followed log has no time limit and would wait for it for ever.</summary>
    internal static async ValueTask<Stream> ConnectTcpAsync(DnsEndPoint address, CancellationToken cancellationToken)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(address, cancellationToken).ConfigureAwait(false);
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10);
            // .NET asks for it later, when it no longer turns a failure into its own exception. Linux has none any more if the connection
            // is reset by then. The socket remembers it.
            _ = socket.RemoteEndPoint;
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> GetConnector(EngineEndpoint endpoint)
    {
        switch (endpoint.Address.Scheme)
        {
            case "npipe" when OperatingSystem.IsWindows():
                var name = GetPipeName(endpoint);
                return (_, cancellationToken) => ConnectPipeAsync(name, cancellationToken);
            case "unix":
                var path = endpoint.Address.LocalPath;
                return (_, cancellationToken) => ConnectSocketAsync(path, cancellationToken);
            case "tcp":
                return (context, cancellationToken) => ConnectTcpAsync(context.DnsEndPoint, cancellationToken);
            default:
                throw new DockerException(
                    $"{endpoint.Address.Scheme}:// is not supported. {endpoint} Use npipe:// on Windows, unix:// or tcp://, also for TLS.");
        }
    }

    // Accepts //./pipe/x, as Docker writes it, and the forms that lost a part of it: ./pipe/x, localhost/pipe/x, /pipe/x and ./x.
    private static string GetPipeName(EngineEndpoint endpoint) =>
        endpoint.Address is { Host: "" or "." or "localhost", Segments: ["/", .. [] or ["pipe/"] or ["/", "pipe/"], var name] }
        && !name.EndsWith('/')
            ? Uri.UnescapeDataString(name)
            : throw new DockerException($"The address of a pipe has to look like npipe:////./pipe/docker_engine. {endpoint}");

    private static async ValueTask<Stream> ConnectPipeAsync(string name, CancellationToken cancellationToken)
    {
        // Anonymous: a program that took the name of the pipe cannot act as this user.
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            // Connecting waits for a pipe that does not exist in the same way as for a busy one.
            while (Directory.EnumerateFiles(@"\\.\pipe\", name).Any())
            {
                try
                {
                    await pipe.ConnectAsync(PipeAttempt, cancellationToken).ConfigureAwait(false);
                    return pipe;
                }
                catch (TimeoutException)
                {
                    // It was busy, or it is gone, which the next round finds out.
                }
            }

            throw new FileNotFoundException("The pipe does not exist.");
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async ValueTask<Stream> ConnectSocketAsync(string path, CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (Exception exception)
        {
            socket.Dispose();
            // .NET calls a missing socket "Address not available" on Linux and "actively refused" on Windows.
            if (exception is SocketException { SocketErrorCode: not SocketError.AccessDenied } && !File.Exists(path))
                throw new FileNotFoundException("The socket does not exist.");

            throw;
        }
    }
}
