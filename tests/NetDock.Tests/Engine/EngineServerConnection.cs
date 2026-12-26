using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace NetDock.Tests.Engine;

/// <summary>One connection of an <see cref="EngineServer"/>.</summary>
/// <param name="stream">The end of the server.</param>
/// <param name="requests">Collects the requests of all connections.</param>
/// <param name="stopped">Cancelled at the end of the test.</param>
internal sealed class EngineServerConnection(Stream stream, ConcurrentQueue<string> requests, CancellationToken stopped)
{
    private readonly StreamReader _reader = new(stream, leaveOpen: true);

    /// <summary>The headers of the last request, a line each.</summary>
    public IReadOnlyList<string> Headers { get; private set; } = [];

    /// <returns>Method and path of the next request, or null when the client closed the connection.</returns>
    public async Task<string?> ReadRequestAsync()
    {
        if (await _reader.ReadLineAsync(stopped) is not { } start)
            return null;

        var headers = new List<string>();
        var bodyLength = 0;
        while (await _reader.ReadLineAsync(stopped) is { Length: > 0 } header)
        {
            headers.Add(header);
            if (header.StartsWith("Content-Length: ", StringComparison.OrdinalIgnoreCase))
                bodyLength = int.Parse(header["Content-Length: ".Length..]);
        }

        Headers = headers;

        // Reading nothing would wait for the next request.
        if (bodyLength > 0)
            await _reader.ReadBlockAsync(new char[bodyLength], stopped);

        var request = start.Replace(" HTTP/1.1", "");
        requests.Enqueue(request);
        return request;
    }

    /// <summary>Answers <c>GET /version</c>, the first request of every <see cref="DockerEngine"/>.</summary>
    public Task AnswerVersionAsync() => AnswerAsync("""{"Version":"29.1.3","ApiVersion":"1.52"}""");

    public Task AnswerAsync(string json, string status = "200 OK") =>
        WriteAsync($"HTTP/1.1 {status}\r\nContent-Length: {json.Length}\r\n\r\n{json}");

    /// <summary>Begins an answer whose end the client does not know yet, as for the log of a container with a terminal.</summary>
    public Task BeginAnswerAsync() =>
        WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/vnd.docker.raw-stream\r\nTransfer-Encoding: chunked\r\n\r\n");

    public Task WriteAsync(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text), stopped).AsTask();

    /// <summary>Closes the connection as an engine does that has not read all of the request: the client learns at once that nothing
    /// more comes. A socket is closed in the other direction only later, because that could destroy an answer on its way.</summary>
    public async Task CloseWithUnreadRequestAsync()
    {
        if (stream is NetworkStream network)
            network.Socket.Shutdown(SocketShutdown.Send);
        else if (stream is SslStream secured)
            await secured.ShutdownAsync();
        else
            return;

        await KeepSilentAsync();
    }

    /// <summary>Breaks the connection off, as when the machine of the engine goes down.</summary>
    public void Reset()
    {
        ((NetworkStream)stream).Socket.LingerState = new LingerOption(enable: true, seconds: 0);
        stream.Dispose();
    }

    /// <summary>Takes everything that still comes, until the client closes the connection.</summary>
    public async Task ReadToEndAsync()
    {
        try
        {
            await stream.CopyToAsync(Stream.Null, stopped);
        }
        catch (IOException)
        {
            // Closed in the middle of the body.
        }
    }

    /// <summary>Keeps the connection open and silent until the end of the test.</summary>
    public Task KeepSilentAsync() => Task.Delay(Timeout.Infinite, stopped);
}
