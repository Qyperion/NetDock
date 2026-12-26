using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Diagnostics;
using System.Net;

namespace NetDock.Tests.Readiness;

public sealed class WaitForHttpTests
{
    private readonly FakeContainer _fake = new();

    [Fact]
    public async Task WaitForHttpAsync_ServerIsNotReadyAtFirst_AsksOnNewConnectionsUntilItIs()
    {
        // Arrange
        using var server = Listen("503 Service Unavailable\r\nSet-Cookie: seen=1", FakeWebServer.HangUp, "302 Found\r\nLocation: /login", "204 No Content");
        var watch = Stopwatch.StartNew();

        // Act
        var endpoint = await _fake.Container.WaitForHttpAsync(80, "/api/health?full=1").WaitAsync(Eventually.Limit);

        // Assert: at least two pauses of a quarter of a second, because .NET itself repeats a request after the server hangs up.
        Assert.Equal(Enumerable.Repeat(Request(server, "/api/health?full=1"), 4), server.Requests);
        Assert.Equal(4, server.Connections);
        Assert.Equal(await _fake.Container.GetHostEndpointAsync(80), endpoint);
        Assert.True(watch.Elapsed > TimeSpan.FromSeconds(0.4), $"The attempts and the pauses between them took only {watch.Elapsed}.");
        Assert.True(await _fake.IsWatchClosedAsync());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("")]
    public async Task WaitForHttpAsync_EveryStatusIsReady_TakesTheFirstAnswer(string path)
    {
        // Arrange
        using var server = Listen("500 Internal Server Error");

        // Act
        await _fake.Container.WaitForHttpAsync(80, path, isReady: _ => true).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(Request(server, "/"), Assert.Single(server.Requests));
    }

    [Fact]
    public async Task WaitForHttpAsync_Redirect_IsNotFollowed()
    {
        // Arrange
        using var server = Listen("302 Found\r\nLocation: /login");
        var statuses = new List<HttpStatusCode>();

        // Act
        await _fake.Container.WaitForHttpAsync(80, isReady: status =>
        {
            statuses.Add(status);
            return true;
        }).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal([HttpStatusCode.Found], statuses);
        Assert.Equal(Request(server, "/"), Assert.Single(server.Requests));
    }

    // Linux then has no address of the other side any more, for which .NET asks outside of what turns failures into its own exception.
    [Fact]
    public async Task TryAsync_ConnectionIsResetAtOnce_ReturnsTheFailure()
    {
        // Arrange
        using var server = Listen(FakeWebServer.Reset);
        using var probe = new HttpProbe(_ => true, Eventually.Limit);

        for (var i = 0; i < 100; i++)
        {
            // Act
            var failure = await probe.TryAsync(new Uri($"http://{FakeContainer.Host}:{server.Port}/"), CancellationToken.None);

            // Assert
            Assert.IsType<HttpRequestException>(failure);
        }
    }

    // A stream of events, for example, answers at once and never ends.
    [Fact]
    public async Task WaitForHttpAsync_BodyThatNeverComes_CountsByItsStatus()
    {
        // Arrange
        using var server = Listen("200 OK\r\nTransfer-Encoding: chunked");

        // Act
        await _fake.Container.WaitForHttpAsync(80).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("", FakeContainer.Host)]
    [InlineData("0.0.0.0", FakeContainer.Host)]
    [InlineData("::", "::1")]
    [InlineData("127.0.0.3", "127.0.0.3")]
    [InlineData("::1", "::1")]
    public async Task WaitForHttpAsync_AddressOfThePort_IsWhereItAsks(string hostIp, string address)
    {
        // Arrange
        using var server = new FakeWebServer(IPAddress.Parse(address), "200 OK");
        _fake.HostIp = hostIp;
        _fake.HostPort = server.Port;

        // Act
        await _fake.Container.WaitForHttpAsync(80).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task WaitForHttpAsync_AttemptWithoutAnAnswer_EndsAfterItsTimeoutAndSaysSo()
    {
        // Arrange
        using var server = new FakeWebServer(FakeWebServer.Silence);
        var fake = new FakeContainer(new DockerEngineOptions { HttpAttemptTimeout = TimeSpan.FromMilliseconds(100) }) { HostPort = server.Port };

        // Act
        var exception = await FailAfterAnAttemptAsync(fake);

        // Assert
        Assert.Contains(
            $"\nLast attempt: http://{FakeContainer.Host}:{server.Port}/ gave no answer within 0.1 s (DockerEngineOptions.HttpAttemptTimeout).\n",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForHttpAsync_AttemptsWithTheLongestTimeout_AreMade()
    {
        // Arrange
        using var server = new FakeWebServer("200 OK");
        var fake = new FakeContainer(new DockerEngineOptions { HttpAttemptTimeout = TimeSpan.FromDays(49) }) { HostPort = server.Port };

        // Act
        await fake.Container.WaitForHttpAsync(80).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task WaitForHttpAsync_ServerAnswersWithAnError_TellsItsStatus()
    {
        // Arrange
        using var server = Listen("503 Service Unavailable");

        // Act
        var exception = await FailAfterAnAttemptAsync(_fake, "/health");

        // Assert
        Assert.Contains(
            $"\nLast attempt: http://{FakeContainer.Host}:{server.Port}/health answered with status 503 (ServiceUnavailable).\nState: ",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, Assert.IsType<HttpRequestException>(exception.InnerException).StatusCode);
    }

    [Fact]
    public async Task WaitForHttpAsync_ServerHangsUp_TellsWhyTheRequestFailed()
    {
        // Arrange
        using var server = Listen(FakeWebServer.HangUp);

        // Act
        var exception = await FailAfterAnAttemptAsync(_fake);

        // Assert
        Assert.Contains(
            $"\nLast attempt: http://{FakeContainer.Host}:{server.Port}/ failed: The response ended prematurely.",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForHttpAsync_PortIsNotPublished_ThrowsAtOnceAndNamesThoseThatAre()
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _fake.Container.WaitForHttpAsync(8080).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal("Container 'db' is Running and has no host port for 8080/tcp. It publishes 80/tcp.", exception.Message);
    }

    [Theory]
    [InlineData("running")]
    [InlineData("paused")]
    [InlineData("restarting")]
    public async Task WaitForHttpAsync_PublishedPortIsNotOpen_WaitsUntilItIs(string status)
    {
        // Arrange
        using var server = Listen("200 OK");
        _fake.Status = status;
        _fake.IsPortOpen = false;

        // Act
        var waiting = _fake.Container.WaitForHttpAsync(80);
        await WaitForTheSecondAttemptAsync(_fake);
        var early = waiting.IsCompleted;
        _fake.Status = "running";
        _fake.IsPortOpen = true;
        await waiting.WaitAsync(Eventually.Limit);

        // Assert
        Assert.False(early);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task WaitForHttpAsync_NextRunHasAnotherPort_AsksThere()
    {
        // Arrange
        using var next = Listen("200 OK");
        using var first = Listen("503 Service Unavailable");

        // Act
        await _fake.Container.WaitForHttpAsync(80, isReady: status =>
        {
            _fake.HostPort = next.Port;
            return status == HttpStatusCode.OK;
        }).WaitAsync(Eventually.Limit);

        // Assert: one inspection tells the state of the container, and one before each attempt the port.
        Assert.Single(first.Requests);
        Assert.Single(next.Requests);
        Assert.Equal(3, _fake.Engine.Requests.Count(r => r.Path == "containers/c1/json"));
    }

    [Fact]
    public async Task WaitForHttpAsync_PortOfTheRunBefore_IsNotAskedAlthoughItAnswers()
    {
        // Arrange
        using var next = new FakeWebServer("200 OK");
        using var before = new FakeWebServer("200 OK");
        var fake = new FakeContainer(isDockerDesktop: true) { HostPort = before.Port, FinishedAt = FakeContainer.Never };
        await fake.Container.GetStateAsync();
        fake.FinishedAt = "2026-05-01T10:00:08Z";
        await fake.Container.GetStateAsync();
        fake.StartedAt = "2026-05-01T10:00:09Z";

        // Act
        var waiting = fake.Container.WaitForHttpAsync(80);
        await WaitForTheSecondAttemptAsync(fake, inspectionsBefore: 2);
        var early = waiting.IsCompleted;
        fake.HostPort = next.Port;
        await waiting.WaitAsync(Eventually.Limit);

        // Assert
        Assert.False(early);
        Assert.Empty(before.Requests);
        Assert.Single(next.Requests);
    }

    [Fact]
    public async Task WaitForHttpAsync_PublishedPortNeverOpens_SaysSo()
    {
        // Arrange
        _fake.IsPortOpen = false;

        // Act
        var exception = await FailAfterAnAttemptAsync(_fake);

        // Assert
        Assert.Contains(
            "\nLast attempt: Container 'db' is Running and publishes 80/tcp, but Docker has opened no host port for it. ",
            exception.Message,
            StringComparison.Ordinal);
    }

    // Nobody looked at the container before its last start.
    [Fact]
    public async Task WaitForHttpAsync_PortMayBeThatOfTheRunBefore_SaysSo()
    {
        // Act
        var exception = await FailAfterAnAttemptAsync(new FakeContainer(isDockerDesktop: true));

        // Assert
        Assert.Contains(
            "\nLast attempt: Container 'db' is Running and publishes 80/tcp, but the host port that Docker Desktop names may still be that of "
            + "the run before.\nState: ",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForHttpAsync_ContainerHasAlreadyStopped_FailsWithItsExitCode()
    {
        // Arrange
        _fake.Exit(3);

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => _fake.Container.WaitForHttpAsync(80).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(3, exception.ExitCode);
    }

    [Fact]
    public async Task WaitForHttpAsync_PredicateThrows_CallerGetsTheException()
    {
        // Arrange
        using var server = Listen("200 OK");
        var failure = new HttpRequestException("thrown by the predicate");

        // Act
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => _fake.Container.WaitForHttpAsync(80, isReady: _ => throw failure).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Same(failure, exception);
    }

    // The wait inspects the container once to learn its state, and then before every attempt.
    private static Task WaitForTheSecondAttemptAsync(FakeContainer fake, int inspectionsBefore = 0) => Eventually.IsTrueAsync(
        "the second attempt has begun", () => fake.Engine.Requests.Count(r => r.Path == "containers/c1/json") >= inspectionsBefore + 3);

    // Lets at least one attempt fail before the container stops, however long that takes.
    private static async Task<ContainerNotReadyException> FailAfterAnAttemptAsync(FakeContainer fake, string path = "/")
    {
        var waiting = fake.Container.WaitForHttpAsync(80, path);
        await WaitForTheSecondAttemptAsync(fake);
        fake.Exit(3);
        return await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));
    }

    private static string Request(FakeWebServer server, string path) => $"GET {path} HTTP/1.1\nHost: {FakeContainer.Host}:{server.Port}";

    private FakeWebServer Listen(params string[] answers)
    {
        var server = new FakeWebServer(answers);
        _fake.HostPort = server.Port;
        return server;
    }
}
