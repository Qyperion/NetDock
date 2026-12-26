using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetDock.Tests.Fakes;

/// <summary>What listens on the published port of a <see cref="FakeContainer"/>. It keeps connections open after an answer, so
/// a client could send further requests on them.</summary>
internal sealed class FakeWebServer : IDisposable
{
    /// <summary>Takes the request and stays silent.</summary>
    public const string Silence = "silence";

    /// <summary>Takes the request and closes the connection.</summary>
    public const string HangUp = "hang up";

    /// <summary>Breaks the connection off before any request, as when nobody listens behind a forwarder.</summary>
    public const string Reset = "reset";

    private readonly TcpListener _listener;
    private readonly Lock _sync = new();
    private readonly List<string> _requests = [];
    private int _connections;

    /// <param name="answers">For each connection a status line, with headers if needed, or one of the constants. The last one
    /// is also for all further connections.</param>
    public FakeWebServer(params string[] answers)
        : this(IPAddress.Parse(FakeContainer.Host), answers)
    {
    }

    /// <inheritdoc cref="FakeWebServer(string[])"/>
    /// <param name="address">Where it listens.</param>
    public FakeWebServer(IPAddress address, params string[] answers)
    {
        _listener = new TcpListener(address, 0);
        _listener.Start();
        _ = AcceptAsync(answers);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>The first line and the headers of every request, a line each.</summary>
    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_sync)
                return [.. _requests];
        }
    }

    public int Connections => Volatile.Read(ref _connections);

    public void Dispose() => _listener.Dispose();

    private async Task AcceptAsync(string[] answers)
    {
        while (true)
        {
            var client = await _listener.AcceptTcpClientAsync();
            _ = ServeAsync(client, answers[Math.Min(Interlocked.Increment(ref _connections), answers.Length) - 1]);
        }
    }

    private async Task ServeAsync(TcpClient client, string answer)
    {
        using var _ = client;
        if (answer == Reset)
        {
            client.LingerState = new LingerOption(enable: true, seconds: 0);
            return;
        }

        var reader = new StreamReader(client.GetStream());
        while (await reader.ReadLineAsync() is { } request)
        {
            while (await reader.ReadLineAsync() is { Length: > 0 } header)
                request += $"\n{header}";

            lock (_sync)
                _requests.Add(request);

            if (answer == HangUp)
                return;

            if (answer != Silence)
                await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {answer}\r\nContent-Length: 0\r\n\r\n"));
        }
    }
}
