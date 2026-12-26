using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;

namespace NetDock.Tests.Engine;

/// <summary>Stands in for an engine behind a real named pipe, Unix socket or TCP port. The test says what happens on each
/// connection.</summary>
internal sealed class EngineServer : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<string> _requests = [];
    private readonly SslServerAuthenticationOptions? _tls;
    private readonly Func<Task>? _beforeHandshake;
    private readonly Task _running;

    private EngineServer(
        Uri address,
        IAsyncEnumerable<Stream> connections,
        Func<EngineServerConnection, Task> serve,
        SslServerAuthenticationOptions? tls = null,
        Func<Task>? beforeHandshake = null)
    {
        Address = address;
        _tls = tls;
        _beforeHandshake = beforeHandshake;
        _running = RunAsync(connections, serve);
    }

    public Uri Address { get; }

    /// <summary>Method and path of all requests so far.</summary>
    public IReadOnlyCollection<string> Requests => _requests;

    /// <summary>Starts a server that answers every request like an engine that has nothing to tell.</summary>
    /// <inheritdoc cref="Start(string, Func{EngineServerConnection, Task}, SslServerAuthenticationOptions?, string, Func{Task}?)"/>
    public static EngineServer Start(string scheme) => Start(scheme, AnswerAsync);

    /// <param name="scheme"><c>npipe</c>, which skips the test where there are no named pipes, <c>unix</c> or <c>tcp</c>.</param>
    /// <param name="serve">Handles one connection, which is closed at its end.</param>
    /// <param name="tls">For a <c>tcp</c> server that speaks TLS. Its certificate is disposed with the server.</param>
    /// <param name="host">The loopback address of a <c>tcp</c> server.</param>
    /// <param name="beforeHandshake">Runs before the TLS handshake of every connection, for which the client waits.</param>
    public static EngineServer Start(
        string scheme,
        Func<EngineServerConnection, Task> serve,
        SslServerAuthenticationOptions? tls = null,
        string host = "127.0.0.1",
        Func<Task>? beforeHandshake = null)
    {
        var address = CreateAddress(scheme);
        if (scheme == "npipe")
            return new EngineServer(address, AcceptPipesAsync(Uri.UnescapeDataString(address.Segments[^1])), serve);

        var listener = scheme == "unix"
            ? new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)
            : new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(scheme == "unix" ? new UnixDomainSocketEndPoint(address.LocalPath) : new IPEndPoint(IPAddress.Parse(host), 0));
        listener.Listen();
        address = scheme == "unix" ? address : new Uri($"tcp://{listener.LocalEndPoint}");
        return new EngineServer(address, AcceptSocketsAsync(listener), serve, tls, beforeHandshake);
    }

    /// <summary>Answers every request on a connection like an engine that has nothing to tell.</summary>
    public static async Task AnswerAsync(EngineServerConnection connection)
    {
        while (await connection.ReadRequestAsync() is { } request)
            await (request == "GET /version" ? connection.AnswerVersionAsync() : connection.AnswerAsync("{}"));
    }

    /// <summary>An address where nothing listens. It has a space, which a URI escapes.</summary>
    public static Uri CreateAddress(string scheme)
    {
        Assert.SkipUnless(scheme != "npipe" || OperatingSystem.IsWindows(), "Named pipes exist only on Windows.");
        var name = $"engine {Guid.NewGuid():N}";
        return new Uri(scheme == "npipe" ? $"npipe:////./pipe/{name}" : $"unix:///{Path.GetTempPath().Replace('\\', '/').TrimStart('/')}{name}.sock");
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
        _stop.Dispose();
        // Otherwise its key stays in a file of this user on Windows.
        _tls?.ServerCertificate?.Dispose();
    }

    // The next instance is there before the last one is served, so the pipe never disappears.
    private static async IAsyncEnumerable<Stream> AcceptPipesAsync(
        string name, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var next = CreatePipe();
        try
        {
            while (true)
            {
                await next.WaitForConnectionAsync(cancellationToken);
                var connected = next;
                next = CreatePipe();
                yield return connected;
            }
        }
        finally
        {
            await next.DisposeAsync();
        }

        NamedPipeServerStream CreatePipe() => new(
            name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    }

    private static async IAsyncEnumerable<Stream> AcceptSocketsAsync(
        Socket listener, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using (listener)
        {
            while (true)
                yield return new NetworkStream(await listener.AcceptAsync(cancellationToken), ownsSocket: true);
        }
    }

    private async Task RunAsync(IAsyncEnumerable<Stream> connections, Func<EngineServerConnection, Task> serve)
    {
        var served = new List<Task>();
        try
        {
            await foreach (var stream in connections.WithCancellation(_stop.Token))
                served.Add(ServeAsync(stream, serve));
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException { SocketErrorCode: SocketError.OperationAborted })
        {
            // The test is over. .NET tells it in the second way when that happens just as the accepting begins.
        }

        await Task.WhenAll(served);
    }

    private async Task ServeAsync(Stream stream, Func<EngineServerConnection, Task> serve)
    {
        await using (stream)
        {
            try
            {
                if (_tls is null)
                {
                    await serve(new EngineServerConnection(stream, _requests, _stop.Token));
                    return;
                }

                if (_beforeHandshake is not null)
                    await _beforeHandshake();

                await using var secured = new SslStream(stream);
                await secured.AuthenticateAsServerAsync(_tls, _stop.Token);
                await serve(new EngineServerConnection(secured, _requests, _stop.Token));
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or AuthenticationException)
            {
                // The client went away, one side did not accept the other, or the test is over.
            }
        }
    }
}
