using NetDock.Containers;
using NetDock.Engine;
using NetDock.Logs;
using NetDock.Tests.Fakes;

using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;

namespace NetDock.Tests.Engine;

public sealed class EngineTransportTests
{
    private const string OnlyOnWindows = "Named pipes exist only on Windows.";
    private const string Context = "the current Docker context 'desktop-linux'";
    private const string Hint = $"comes from {Context}. Is Docker running, and may this user connect to it?";
    private const string HintAfterConnecting = $"comes from {Context}. The engine may have carried out the request all the same.";

    private static readonly EngineRequest Create = new(HttpMethod.Post, "containers/create", "create container 'db'")
    {
        Content = new StringContent("{}"),
    };
    private static readonly EngineRequest Follow = new(HttpMethod.Get, "containers/c1/logs", "read the log of container 'db'");

    [Theory]
    [InlineData("npipe", "localhost")]
    [InlineData("unix", "localhost")]
    [InlineData("tcp", "127.0.0.1")]
    public async Task ConnectAsync_EveryTransport_ReachesTheEngine(string scheme, string host)
    {
        // Arrange
        await using var server = EngineServer.Start(scheme);

        // Act
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = server.Address });
        await engine.Client.SendAsync(Create, CancellationToken.None);

        // Assert
        Assert.Equal(["GET /version", "POST /v1.44/containers/create"], server.Requests);
        Assert.Equal(host, engine.Host);
    }

    [Theory(Skip = OnlyOnWindows, SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    [InlineData("npipe:////./pipe/{0}")]
    [InlineData("npipe://./pipe/{0}")]
    [InlineData("npipe://localhost/pipe/{0}")]
    [InlineData("npipe:///pipe/{0}")]
    [InlineData("npipe://./{0}")]
    public async Task ConnectAsync_EveryFormOfAPipeAddress_ReachesThePipe(string form)
    {
        // Arrange
        await using var server = EngineServer.Start("npipe");
        var address = new Uri(string.Format(form, server.Address.Segments[^1]));

        // Act
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = address });

        // Assert
        Assert.Equal(["GET /version"], server.Requests);
    }

    [Theory(Skip = OnlyOnWindows, SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    [InlineData("npipe:////server/pipe/docker_engine")]
    [InlineData("npipe://server/pipe/docker_engine")]
    [InlineData("npipe:////./pipe/docker/engine")]
    [InlineData("npipe:////./pipe/")]
    [InlineData("npipe://./pipe/")]
    [InlineData("npipe://")]
    public async Task ConnectAsync_AddressOfNoLocalPipe_Throws(string address)
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = new Uri(address) }));

        // Assert
        Assert.Equal(
            $"The address of a pipe has to look like npipe:////./pipe/docker_engine. The address {address} comes from DockerEngineOptions.Endpoint.",
            exception.Message);
    }

    [Theory]
    [InlineData("ssh://user@build-server")]
    [InlineData("https://build-server:2376")]
    [InlineData("http://build-server:2375")]
    public async Task ConnectAsync_UnsupportedAddress_ThrowsWithItAndItsSource(string address)
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = new Uri(address) }));

        // Assert
        Assert.Equal(
            $"{new Uri(address).Scheme}:// is not supported. The address {address} comes from DockerEngineOptions.Endpoint. "
            + "Use npipe:// on Windows, unix:// or tcp://, also for TLS.",
            exception.Message);
    }

    [Fact(Skip = "Named pipes are supported on Windows.", SkipType = typeof(Platform), SkipWhen = nameof(Platform.IsWindows))]
    public async Task ConnectAsync_PipeOutsideWindows_IsNotSupported()
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = new Uri("npipe:////./pipe/docker_engine") }));

        // Assert
        Assert.StartsWith("npipe:// is not supported.", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("npipe", "The pipe does not exist.")]
    [InlineData("unix", "The socket does not exist.")]
    public async Task ConnectAsync_NothingAtTheAddress_ThrowsWithTheAddressAndItsSource(string scheme, string reason)
    {
        // Arrange
        var address = EngineServer.CreateAddress(scheme);

        // Act
        var exception = await FailToConnectAsync(address);

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.Equal($"Docker failed to tell its version: {reason} The address {address.OriginalString} {Hint}", exception.Message);
    }

    [Fact]
    public async Task ConnectAsync_ClosedPort_ThrowsWithTheAddressAndItsSource()
    {
        // Arrange: a socket holds the port without listening, so no other server on this machine can get it.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var address = new Uri($"tcp://{socket.LocalEndPoint}");

        // Act
        var exception = await FailToConnectAsync(address);

        // Assert
        Assert.IsType<SocketException>(exception.InnerException?.InnerException);
        Assert.EndsWith($". The address {address.OriginalString} {Hint}", exception.Message, StringComparison.Ordinal);
    }

    [Theory(Skip = "Windows has no file modes.", SkipType = typeof(Platform), SkipWhen = nameof(Platform.IsWindows))]
    [InlineData("docker.sock")]
    [InlineData("")]
    [UnsupportedOSPlatform("windows")]
    public async Task ConnectAsync_SocketOrDirectoryWithoutPermission_ThrowsWithTheReason(string closed)
    {
        // Arrange
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "The root user may connect to every socket.");
        var directory = Directory.CreateTempSubdirectory("engine-").FullName;
        var address = new Uri($"unix://{directory}/docker.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(address.LocalPath));
        listener.Listen();
        File.SetUnixFileMode(Path.Combine(directory, closed), UnixFileMode.None);

        // Act
        var exception = await FailToConnectAsync(address);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(directory, recursive: true);

        // Assert
        Assert.Equal($"Docker failed to tell its version: Permission denied. The address {address.OriginalString} {Hint}", exception.Message);
    }

    [Fact(Skip = OnlyOnWindows, SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    [SupportedOSPlatform("windows")]
    public async Task ConnectAsync_PipeWithoutPermission_ThrowsWithTheReason()
    {
        // Arrange
        var address = EngineServer.CreateAddress("npipe");
        var onlyTheSystem = new PipeSecurity();
        onlyTheSystem.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        await using var pipe = NamedPipeServerStreamAcl.Create(
            Uri.UnescapeDataString(address.Segments[^1]),
            PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, onlyTheSystem);

        // Act
        var exception = await FailToConnectAsync(address);

        // Assert
        Assert.IsType<UnauthorizedAccessException>(exception.InnerException?.InnerException);
        Assert.EndsWith($". The address {address.OriginalString} {Hint}", exception.Message, StringComparison.Ordinal);
    }

    [Fact(Skip = OnlyOnWindows, SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task ConnectAsync_BusyPipeThatDisappears_ThrowsBeforeTheRequestTimeout()
    {
        // Arrange
        var address = EngineServer.CreateAddress("npipe");
        var name = Uri.UnescapeDataString(address.Segments[^1]);
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync();

        // Act
        var failing = FailToConnectAsync(address);
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        var waited = !failing.IsCompleted;
        await client.DisposeAsync();
        await pipe.DisposeAsync();
        var exception = await failing;

        // Assert
        Assert.True(waited);
        Assert.StartsWith("Docker failed to tell its version: The pipe does not exist.", exception.Message, StringComparison.Ordinal);
    }

    [Fact(Skip = OnlyOnWindows, SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    [SupportedOSPlatform("windows")]
    public async Task ConnectAsync_AnotherProgramBehindThePipe_CannotActAsTheUser()
    {
        // Arrange: getUser runs once before the test. As the anonymous user .NET cannot load an assembly, and it remembers that
        // failure for the whole process.
        var getUser = () => WindowsIdentity.GetCurrent().Name;
        getUser();
        var user = "";
        var address = EngineServer.CreateAddress("npipe");
        await using var pipe = new NamedPipeServerStream(
            Uri.UnescapeDataString(address.Segments[^1]), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var failing = FailToConnectAsync(address);
        await pipe.WaitForConnectionAsync();
        await pipe.ReadExactlyAsync(new byte[1]);

        // Act
        var exception = Record.Exception(() => pipe.RunAsClient(() => user = getUser()));
        await pipe.DisposeAsync();
        await failing;

        // Assert
        Assert.IsType<SecurityException>(exception);
        Assert.Equal("", user);
    }

    // Otherwise a command, which has no time limit, would wait for ever for a machine that has lost its power.
    [Fact]
    public async Task ConnectTcpAsync_OpenPort_AsksFromTimeToTimeWhetherTheOtherSideIsStillThere()
    {
        // Arrange
        await using var server = EngineServer.Start("tcp");

        // Act
        await using var connection = await EngineTransport.ConnectTcpAsync(
            new DnsEndPoint(server.Address.Host, server.Address.Port), CancellationToken.None);

        // Assert
        var socket = ((NetworkStream)connection).Socket;
        Assert.NotEqual(0, socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive));
        Assert.Equal(30, socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime));
        Assert.Equal(10, socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval));
    }

    // For example a forwarder without an engine behind it. Linux then has no address of the other side any more, for which .NET asks later.
    [Fact]
    public async Task ConnectAsync_ConnectionIsResetAtOnce_ThrowsADockerException()
    {
        // Arrange
        await using var server = EngineServer.Start("tcp", connection =>
        {
            connection.Reset();
            return Task.CompletedTask;
        });

        for (var i = 0; i < 50; i++)
        {
            // Act
            var exception = await FailToConnectAsync(server.Address);

            // Assert
            Assert.StartsWith("Docker failed to tell its version: ", exception.Message, StringComparison.Ordinal);
        }
    }

    // The name leads to IPv6 first.
    [Fact]
    public async Task ConnectTcpAsync_NobodyListensOnTheFirstAddress_TriesTheNextOne()
    {
        // Arrange
        await using var server = EngineServer.Start("tcp");

        // Act
        await using var connection = await EngineTransport.ConnectTcpAsync(
            new DnsEndPoint("localhost", server.Address.Port), CancellationToken.None);

        // Assert
        Assert.True(((NetworkStream)connection).Socket.Connected);
    }

    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    public async Task ConnectAsync_SilentEngine_ThrowsAfterTheRequestTimeout(string scheme)
    {
        // Arrange
        await using var server = EngineServer.Start(scheme, connection => connection.KeepSilentAsync());

        // Act
        var exception = await FailToConnectAsync(server.Address, TimeSpan.FromMilliseconds(200));

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.Equal(
            $"Docker failed to tell its version: no answer within 0.2 s (DockerEngineOptions.RequestTimeout). "
            + $"The address {server.Address.OriginalString} comes from {Context}.",
            exception.Message);
    }

    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    [InlineData("tcp")]
    public async Task SendAsync_ManyRequestsAtOnce_AreAllAnswered(string scheme)
    {
        // Arrange
        await using var server = EngineServer.Start(scheme);
        using var client = CreateClient(server);

        // Act
        await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => client.SendAsync(Create, CancellationToken.None)));

        // Assert
        Assert.Equal(64, server.Requests.Count);
    }

    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    public async Task SendAsync_EngineClosesAnIdleConnectionJustThen_SucceedsAndSendsTheRequestOnce(string scheme)
    {
        // Arrange
        await using var server = EngineServer.Start(scheme, async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.AnswerAsync("{}");
            await connection.ReadRequestAsync();
        });
        using var client = CreateClient(server);
        await client.SendAsync(Create, CancellationToken.None);

        // Act
        var status = await client.SendAsync(Create, CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData("npipe", "POST")]
    [InlineData("npipe", "DELETE")]
    [InlineData("npipe", "GET")]
    [InlineData("unix", "POST")]
    [InlineData("unix", "DELETE")]
    [InlineData("unix", "GET")]
    [InlineData("tcp", "POST")]
    [InlineData("tcp", "DELETE")]
    [InlineData("tcp", "GET")]
    public async Task SendAsync_ConnectionClosesWithoutAnAnswer_ThrowsAndDoesNotSendTheRequestAgain(string scheme, string method)
    {
        // Arrange
        await using var server = EngineServer.Start(scheme, connection => connection.ReadRequestAsync());
        using var client = CreateClient(server);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(WithoutBody(method), CancellationToken.None));

        // Assert
        Assert.Equal([$"{method} /containers/c1"], server.Requests);
        Assert.Null(exception.StatusCode);
        Assert.StartsWith("Docker failed to change container 'db': The response ended prematurely.", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith($"The address {server.Address.OriginalString} {HintAfterConnecting}", exception.Message, StringComparison.Ordinal);
    }

    // The engine starts no container when the request has a body, and one of unknown length is a body to it.
    [Theory]
    [InlineData("POST")]
    [InlineData("DELETE")]
    [InlineData("GET")]
    public async Task SendAsync_RequestWithoutABody_SaysThatItsLengthIsZero(string method)
    {
        // Arrange
        IReadOnlyList<string> headers = [];
        await using var server = EngineServer.Start("unix", async connection =>
        {
            await connection.ReadRequestAsync();
            headers = connection.Headers;
            await connection.AnswerAsync("{}");
        });
        using var client = CreateClient(server);

        // Act
        await client.SendAsync(WithoutBody(method), CancellationToken.None);

        // Assert
        Assert.Equal(["Host: docker", "Content-Length: 0"], headers);
    }

    [Fact]
    public async Task SendAsync_Redirection_IsNotFollowed()
    {
        // Arrange
        await using var server = EngineServer.Start("unix", async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.WriteAsync("HTTP/1.1 301 Moved Permanently\r\nLocation: /v1.44/containers/json\r\nContent-Length: 0\r\n\r\n");
        });
        using var client = CreateClient(server);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(Follow, CancellationToken.None));

        // Assert
        Assert.Equal(HttpStatusCode.MovedPermanently, exception.StatusCode);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\n{}")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n2\r\n{}\r\n")]
    [InlineData("HTTP/1.1 404 Not Found\r\nContent-Length: 100\r\n\r\n{}")]
    [InlineData("Docker\r\n\r\n")]
    public async Task SendAsync_BrokenAnswer_Throws(string answer)
    {
        // Arrange
        await using var server = EngineServer.Start("unix", async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.WriteAsync(answer);
        });
        using var client = CreateClient(server);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(Create, CancellationToken.None));

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.StartsWith("Docker failed to create container 'db': ", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("An error occurred while sending the request", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith($"The address {server.Address.OriginalString} {HintAfterConnecting}", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_AnswerThatStopsHalfway_ThrowsAfterTheRequestTimeout()
    {
        // Arrange
        await using var server = EngineServer.Start("unix", async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\n{");
            await connection.KeepSilentAsync();
        });
        using var client = CreateClient(server, TimeSpan.FromMilliseconds(500));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => client.SendAsync(Create, CancellationToken.None).WaitAsync(Eventually.Limit));

        // Assert
        Assert.StartsWith(
            "Docker failed to create container 'db': no answer within 0.5 s (DockerEngineOptions.RequestTimeout).",
            exception.Message,
            StringComparison.Ordinal);
    }

    // The engine reads no more of an upload that it refuses. .NET would go on sending, on a pipe for ever, and lose the reason.
    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    [InlineData("tcp")]
    public async Task SendAsync_EngineRefusesAnUploadBeforeItsEnd_ThrowsWithTheReason(string scheme)
    {
        // Arrange
        const string refusal = """{"message":"no space left on device"}""";
        await using var server = EngineServer.Start(scheme, async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.WriteAsync($"HTTP/1.1 500 Internal Server Error\r\nContent-Length: {refusal.Length}\r\n\r\n{refusal}");
            await connection.CloseWithUnreadRequestAsync();
        });
        using var client = CreateClient(server);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => client.SendAsync(Upload(), CancellationToken.None).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Equal("Docker failed to write '/data/big' in container 'db': no space left on device", exception.Message);
    }

    // Until then the engine would answer nothing else about the container.
    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    [InlineData("tcp")]
    public async Task SendAsync_UploadIsCancelled_ClosesTheConnection(string scheme)
    {
        // Arrange
        var closed = new TaskCompletionSource();
        using var cancellation = new CancellationTokenSource();
        await using var server = EngineServer.Start(scheme, async connection =>
        {
            await connection.ReadRequestAsync();
            await cancellation.CancelAsync();
            await connection.ReadToEndAsync();
            closed.TrySetResult();
        });
        using var client = CreateClient(server);

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(Upload(), cancellation.Token).WaitAsync(Eventually.Limit));

        // Assert
        await closed.Task.WaitAsync(Eventually.Limit);
    }

    // Reading then fails, instead of ending.
    [Fact]
    public async Task SendAsync_ConnectionIsResetDuringAnUpload_Throws()
    {
        // Arrange
        await using var server = EngineServer.Start("tcp", async connection =>
        {
            await connection.ReadRequestAsync();
            connection.Reset();
        });
        using var client = CreateClient(server);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => client.SendAsync(Upload(), CancellationToken.None).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Null(exception.StatusCode);
    }

    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    [InlineData("tcp")]
    public async Task SendAsync_ConnectionClosesDuringAnUpload_Throws(string scheme)
    {
        // Arrange
        await using var server = EngineServer.Start(scheme, async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.CloseWithUnreadRequestAsync();
        });
        using var client = CreateClient(server);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => client.SendAsync(Upload(), CancellationToken.None).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.StartsWith(
            "Docker failed to write '/data/big' in container 'db': The response ended prematurely.", exception.Message, StringComparison.Ordinal);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    public async Task SendAsync_CallerCancels_ThrowsOperationCanceled(string scheme)
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        await using var server = EngineServer.Start(scheme, async connection =>
        {
            await connection.ReadRequestAsync();
            await cancellation.CancelAsync();
            await connection.KeepSilentAsync();
        });
        using var client = CreateClient(server);

        // Act
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(Create, cancellation.Token));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    public async Task OpenAsync_BodyLaterThanTheRequestTimeout_IsReadToItsEnd(string scheme)
    {
        // Arrange: the engine has to begin its answer in time, also on a busy machine.
        var timeout = TimeSpan.FromSeconds(2);
        await using var server = EngineServer.Start(scheme, async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.BeginAnswerAsync();
            await Task.Delay(timeout + TimeSpan.FromSeconds(0.5));
            await connection.WriteAsync("4\r\nlate\r\n0\r\n\r\n");
        });
        using var client = CreateClient(server, timeout);

        // Act
        using var answer = await client.OpenAsync(Follow, CancellationToken.None);
        var body = await answer.Content.ReadAsStringAsync();

        // Assert
        Assert.Equal("late", body);
    }

    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    public async Task OpenAsync_CallerCancelsWhileTheBodyIsRead_EndsTheReading(string scheme)
    {
        // Arrange
        await using var server = EngineServer.Start(scheme, async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.BeginAnswerAsync();
            await connection.KeepSilentAsync();
        });
        using var client = CreateClient(server);
        using var cancellation = new CancellationTokenSource();
        using var answer = await client.OpenAsync(Follow, CancellationToken.None);
        await using var body = await answer.Content.ReadAsStreamAsync();

        // Act
        var reading = body.ReadAsync(new byte[1], cancellation.Token).AsTask();
        await cancellation.CancelAsync();

        // Assert
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Eventually.Limit));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    public async Task OpenAsync_AnswerDisposedBeforeItsEnd_ClosesTheConnection(string scheme)
    {
        // Arrange
        var closed = new TaskCompletionSource();
        await using var server = EngineServer.Start(scheme, async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.BeginAnswerAsync();
            try
            {
                await connection.ReadRequestAsync();
            }
            finally
            {
                closed.SetResult();
            }
        });
        using var client = CreateClient(server);
        var answer = await client.OpenAsync(Follow, CancellationToken.None);

        // Act
        answer.Dispose();

        // Assert
        await closed.Task.WaitAsync(Eventually.Limit);
    }

    // By default .NET reads on for up to two seconds, which is too short to be measured on a busy machine.
    [Fact]
    public void CreateHandler_AnswerDisposedBeforeItsEnd_DoesNotReadTheRest()
    {
        // Act
        using var handler = SingleUseConnections.CreateHandler();

        // Assert
        Assert.Equal(TimeSpan.Zero, handler.ResponseDrainTimeout);
    }

    [Theory]
    [InlineData("npipe")]
    [InlineData("unix")]
    [InlineData("tcp")]
    public async Task DisposeAsync_LogIsStillFollowed_EndsTheReadingAndClosesTheConnection(string scheme)
    {
        // Arrange
        var closed = new TaskCompletionSource();
        await using var server = EngineServer.Start(scheme, async connection =>
        {
            if (await connection.ReadRequestAsync() == "GET /version")
            {
                await connection.AnswerVersionAsync();
                return;
            }

            await connection.BeginAnswerAsync();
            await connection.WriteAsync("6\r\nfirst\n\r\n");
            try
            {
                await connection.ReadRequestAsync();
            }
            finally
            {
                closed.SetResult();
            }
        });
        var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = server.Address });
        var log = new DockerContainer(engine, "c1", "db").ReadLogsAsync(new LogOptions { Follow = true }).GetAsyncEnumerator();
        await log.MoveNextAsync();
        var nextLine = log.MoveNextAsync().AsTask();

        // Act
        await engine.DisposeAsync();

        // Assert
        var exception = await Assert.ThrowsAsync<DockerException>(() => nextLine.WaitAsync(Eventually.Limit));
        Assert.Equal("Docker failed to read the log of container 'db': the connection was disposed.", exception.Message);
        await closed.Task.WaitAsync(Eventually.Limit);
    }

    private static EngineRequest WithoutBody(string method) => new(new HttpMethod(method), "containers/c1", "change container 'db'");

    // Longer than what any connection keeps for a server that does not read, and of a length that only its end tells.
    private static EngineRequest Upload() => new(HttpMethod.Put, "containers/c1/archive", "write '/data/big' in container 'db'")
    {
        Content = new StreamContent(new PieceStream(new byte[32 * 1024 * 1024])),
    };

    private static EngineClient CreateClient(EngineServer server, TimeSpan? timeout = null)
    {
        var endpoint = new EngineEndpoint(server.Address, Context);
        var options = new DockerEngineOptions { RequestTimeout = timeout ?? TimeSpan.FromMinutes(1) };
        return new EngineClient(EngineTransport.CreateHandler(endpoint), options, endpoint);
    }

    private static Task<DockerException> FailToConnectAsync(Uri address, TimeSpan? timeout = null) => Assert.ThrowsAsync<DockerException>(
        () => DockerEngine.ConnectAsync(
            new EngineEndpoint(address, Context),
            new DockerEngineOptions { RequestTimeout = timeout ?? TimeSpan.FromMinutes(1) },
            CancellationToken.None));
}
