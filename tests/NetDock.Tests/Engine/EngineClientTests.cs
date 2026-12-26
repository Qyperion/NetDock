using NetDock.Engine;
using NetDock.Tests.Fakes;

using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace NetDock.Tests.Engine;

public sealed class EngineClientTests
{
    private static readonly EngineRequest Start = new(HttpMethod.Post, "containers/c1/start", "start container 'db'");

    [Fact]
    public async Task SendAsync_AcceptedStatus_ReturnsIt()
    {
        // Arrange
        var handler = new FakeEngineHandler().Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.NotModified);
        using var client = handler.CreateClient();

        // Act
        var status = await client.SendAsync(Start with { AlsoAccepted = [HttpStatusCode.NotModified] }, CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.NotModified, status);
        Assert.Equal("/containers/c1/start", Assert.Single(handler.Requests).Uri.AbsolutePath);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"message":"No such container: c1"}""", "No such container: c1")]
    [InlineData(HttpStatusCode.NotModified, null, "status 304 without a message.")]
    [InlineData(HttpStatusCode.BadGateway, "The proxy has no engine", "The proxy has no engine")]
    [InlineData(HttpStatusCode.InternalServerError, """{"code":1}""", """{"code":1}""")]
    [InlineData(HttpStatusCode.InternalServerError, """{"message":""}""", """{"message":""}""")]
    public async Task SendAsync_UnexpectedStatus_ThrowsWithStatusAndMessage(HttpStatusCode status, string? body, string reason)
    {
        // Arrange
        using var client = new FakeEngineHandler().Answer(HttpMethod.Post, "containers/c1/start", status, body).CreateClient();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(Start, CancellationToken.None));

        // Assert
        Assert.Equal(status, exception.StatusCode);
        Assert.Equal($"Docker failed to start container 'db': {reason}", exception.Message);
    }

    [Fact]
    public async Task SendAsync_LongAnswerThatIsNotJson_IsCutInTheMessage()
    {
        // Arrange
        using var client = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.BadGateway, $"<html>{new string('x', 10_000)}")
            .CreateClient();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(Start, CancellationToken.None));

        // Assert
        Assert.Equal($"Docker failed to start container 'db': <html>{new string('x', 494)}…", exception.Message);
    }

    // For a failed mount Docker writes the paths first and the cause at the very end.
    [Fact]
    public async Task SendAsync_LongMessageOfTheEngine_IsKeptToItsEnd()
    {
        // Arrange
        var reason = $"error mounting {new string('x', 10_000)}: not a directory";
        using var client = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.BadRequest, $$"""{"message":"{{reason}}"}""")
            .CreateClient();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(Start, CancellationToken.None));

        // Assert
        Assert.Equal($"Docker failed to start container 'db': {reason}", exception.Message);
    }

    // Another server may listen at the address, for example a proxy.
    [Theory]
    [InlineData(HttpStatusCode.OK, null)]
    [InlineData(HttpStatusCode.BadGateway, "Docker failed to start container 'db': нема двигуна")]
    public async Task SendAsync_AnswerInAnUnknownCharacterSet_IsReadAsUtf8(HttpStatusCode status, string? failure)
    {
        // Arrange
        var content = new StringContent("""{"message":"нема двигуна"}""");
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json; charset=klingon");
        using var client = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/start", (_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = content }))
            .CreateClient();
        EngineError? answer = null;

        // Act
        var exception = await Record.ExceptionAsync(
            async () => answer = await client.SendAsync(Start, EngineJsonContext.Default.EngineError, CancellationToken.None));

        // Assert
        Assert.Equal(failure, (exception as DockerException)?.Message);
        Assert.Equal(failure is null ? "нема двигуна" : null, answer?.Message);
    }

    [Fact]
    public async Task SendAsync_JsonAnswer_IsRead()
    {
        // Arrange
        using var client = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.OK, """{"message":"привіт"}""")
            .CreateClient();

        // Act
        var answer = await client.SendAsync(Start, EngineJsonContext.Default.EngineError, CancellationToken.None);

        // Assert
        Assert.Equal("привіт", answer.Message);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("")]
    public async Task SendAsync_AnswerOfAnotherShape_Throws(string body)
    {
        // Arrange
        using var client = new FakeEngineHandler().Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.OK, body).CreateClient();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => client.SendAsync(Start, EngineJsonContext.Default.EngineError, CancellationToken.None));

        // Assert
        Assert.Equal(HttpStatusCode.OK, exception.StatusCode);
        Assert.StartsWith("Docker failed to start container 'db': unexpected answer.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_RequestWithContent_CanBeSentAgain()
    {
        // Arrange
        var handler = new FakeEngineHandler().Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.OK);
        using var client = handler.CreateClient();
        var request = Start with { Content = new StringContent("{}") };

        // Act
        await client.SendAsync(request, CancellationToken.None);
        await client.SendAsync(request, CancellationToken.None);

        // Assert
        Assert.Equal(["{}", "{}"], handler.Requests.Select(r => r.Body));
    }

    [Fact]
    public async Task SendAsync_NoAnswerInTime_ThrowsWithoutStatus()
    {
        // Arrange
        using var client = Silent().CreateClient(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(50) });

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(Start, CancellationToken.None));

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.Equal(
            $"Docker failed to start container 'db': no answer within 0.05 s (DockerEngineOptions.RequestTimeout). {FakeEngineHandler.Source}",
            exception.Message);
    }

    [Fact]
    public async Task SendAsync_NoAnswerInTheExtraTimeEither_ThrowsWithBothTimes()
    {
        // Arrange
        using var client = Silent().CreateClient(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(50) });

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => client.SendAsync(Start with { ExtraTime = TimeSpan.FromMilliseconds(100) }, CancellationToken.None));

        // Assert
        Assert.StartsWith(
            "Docker failed to start container 'db': no answer within 0.15 s (DockerEngineOptions.RequestTimeout and 0.1 s more).",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(50, Timeout.Infinite)]
    [InlineData(Timeout.Infinite, 50)]
    [InlineData(50, long.MaxValue / TimeSpan.TicksPerMillisecond)]
    public async Task SendAsync_NoLimitForTheRequestOrItsExtraTime_WaitsForTheAnswer(long requestTimeout, long extraTime)
    {
        // Arrange
        using var client = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/start", async (_, cancellationToken) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
                return FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent);
            })
            .CreateClient(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(requestTimeout) });

        // Act
        var status = await client.SendAsync(Start with { ExtraTime = TimeSpan.FromMilliseconds(extraTime) }, CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
    }

    [Fact]
    public async Task SendAsync_CallerCancels_ThrowsOperationCanceled()
    {
        // Arrange
        using var client = Silent().CreateClient();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        // Act
        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => client.SendAsync(Start, cancellation.Token));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError, " Is Docker running, and may this user connect to it?")]
    [InlineData(HttpRequestError.NameResolutionError, " Is Docker running, and may this user connect to it?")]
    [InlineData(HttpRequestError.SecureConnectionError, "")]
    [InlineData(HttpRequestError.ResponseEnded, " The engine may have carried out the request all the same.")]
    [InlineData(HttpRequestError.Unknown, " The engine may have carried out the request all the same.")]
    public async Task SendAsync_ConnectionFails_ThrowsWithCause(HttpRequestError error, string hint)
    {
        // Arrange
        var cause = new HttpRequestException(error, "The pipe is closed.");
        using var client = new FakeEngineHandler().Answer(HttpMethod.Post, "containers/c1/start", (_, _) => throw cause).CreateClient();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(Start, CancellationToken.None));

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.Same(cause, exception.InnerException);
        Assert.Equal($"Docker failed to start container 'db': The pipe is closed. {FakeEngineHandler.Source}{hint}", exception.Message);
    }

    [Fact]
    public async Task SendAsync_DisposedMeanwhile_ThrowsDockerException()
    {
        // Arrange
        using var client = Silent().CreateClient();
        var sending = client.SendAsync(Start, CancellationToken.None);

        // Act
        client.Dispose();

        // Assert
        var exception = await Assert.ThrowsAsync<DockerException>(() => sending);
        Assert.Equal("Docker failed to start container 'db': the connection was disposed.", exception.Message);
    }

    [Fact]
    public async Task SendAsync_DisposedBefore_ThrowsDockerException()
    {
        // Arrange
        var client = Silent().CreateClient();
        client.Dispose();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(Start, CancellationToken.None));

        // Assert
        Assert.Equal("Docker failed to start container 'db': the connection was disposed.", exception.Message);
    }

    [Fact]
    public async Task OpenAsync_BodyLaterThanTheRequestTimeout_CanStillBeRead()
    {
        // Arrange
        var body = new Pipe();
        var response = new HttpResponseMessage { Content = new StreamContent(body.Reader.AsStream()) };
        using var client = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/start", (_, _) => Task.FromResult(response))
            .CreateClient(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(500) });

        // Act
        using var opened = await client.OpenAsync(Start, CancellationToken.None);
        var reading = opened.Content.ReadAsStringAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(800));
        await body.Writer.WriteAsync(Encoding.UTF8.GetBytes("late"));
        await body.Writer.CompleteAsync();

        // Assert
        Assert.Equal("late", await reading);
    }

    [Fact]
    public async Task OpenAsync_UnexpectedStatus_ThrowsWithStatusAndMessage()
    {
        // Arrange
        using var client = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.Conflict, """{"message":"The container is not running"}""")
            .CreateClient();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.OpenAsync(Start, CancellationToken.None));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("Docker failed to start container 'db': The container is not running", exception.Message);
    }

    [Fact]
    public async Task OpenAsync_Answer_KeepsItsHeaders()
    {
        // Arrange
        var response = new HttpResponseMessage { Content = new StringContent("log", Encoding.UTF8, "application/vnd.docker.raw-stream") };
        using var client = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/start", (_, _) => Task.FromResult(response))
            .CreateClient();

        // Act
        using var opened = await client.OpenAsync(Start, CancellationToken.None);

        // Assert
        Assert.Equal("application/vnd.docker.raw-stream", opened.Content.Headers.ContentType?.MediaType);
    }

    // It would go on when the client is disposed, and block a thread.
    [Fact]
    public async Task OpenAsync_BodyReadWithoutAwait_IsNotSupported()
    {
        // Arrange
        using var client = new FakeEngineHandler().Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.OK, "{}").CreateClient();
        using var opened = await client.OpenAsync(Start, CancellationToken.None);
        await using var body = await opened.Content.ReadAsStreamAsync();

        // Act & Assert
        Assert.Throws<NotSupportedException>(() => body.Read(new byte[1], 0, 1));
    }

    [Theory]
    [InlineData("1.42", "/v1.42/containers/c1/start")]
    [InlineData("1.43", "/v1.43/containers/c1/start")]
    [InlineData("1.44", "/v1.44/containers/c1/start")]
    [InlineData("1.57", "/v1.44/containers/c1/start")]
    [InlineData("2.0", "/v1.44/containers/c1/start", "1.44")]
    public async Task NegotiateVersionAsync_SupportedEngine_SetsTheVersionOfLaterRequests(string apiVersion, string path, string oldest = "1.24")
    {
        // Arrange
        var handler = Engine($$"""{"Version":"29.1.3","ApiVersion":"{{apiVersion}}","MinAPIVersion":"{{oldest}}"}""");
        using var client = handler.CreateClient();

        // Act
        await client.NegotiateVersionAsync(CancellationToken.None);
        await client.SendAsync(Start, CancellationToken.None);

        // Assert
        Assert.Equal(["/version", path], handler.Requests.Select(r => r.Uri.AbsolutePath));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(""","Platform":{"Name":""}""", false)]
    [InlineData(""","Platform":{"Name":"Docker Engine - Community"}""", false)]
    [InlineData(""","Platform":{"Name":"Docker Desktop 4.103.0 (210443)"}""", true)]
    public async Task NegotiateVersionAsync_Platform_TellsDockerDesktopFromOtherEngines(string platform, bool isDockerDesktop)
    {
        // Arrange
        using var client = Engine($$"""{"Version":"29.1.3","ApiVersion":"1.52"{{platform}}}""").CreateClient();

        // Act
        var engine = await client.NegotiateVersionAsync(CancellationToken.None);

        // Assert
        Assert.Equal(isDockerDesktop, engine.IsDockerDesktop);
    }

    [Theory]
    [InlineData("20.10.24", "1.41")]
    [InlineData("1.8.3", "1.9")]
    public async Task NegotiateVersionAsync_OldEngine_ThrowsWithBothVersions(string version, string apiVersion)
    {
        // Arrange
        var options = new DockerEngineOptions();
        var endpoint = new EngineEndpoint(new Uri("tcp://build-server:2375"), "the environment variable DOCKER_HOST");
        using var client = new EngineClient(Engine($$"""{"Version":"{{version}}","ApiVersion":"{{apiVersion}}"}"""), options, endpoint);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.NegotiateVersionAsync(CancellationToken.None));

        // Assert
        Assert.Equal(
            $"Docker Engine 23 (API version 1.42) or newer is needed, and this is {version} (API version {apiVersion}). "
            + "The address tcp://build-server:2375 comes from the environment variable DOCKER_HOST.",
            exception.Message);
    }

    [Fact]
    public async Task NegotiateVersionAsync_EngineThatNoLongerKnowsTheVersionsOfTheLibrary_Throws()
    {
        // Arrange
        using var client = Engine("""{"Version":"35.0.1","ApiVersion":"1.70","MinAPIVersion":"1.45"}""").CreateClient();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.NegotiateVersionAsync(CancellationToken.None));

        // Assert
        Assert.Equal(
            "Docker Engine 35.0.1 needs a newer version of this library: it knows no API version before 1.45, "
            + $"and the library none after 1.44. {FakeEngineHandler.Source}",
            exception.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "<html>", "<html>.")]
    [InlineData(HttpStatusCode.OK, "<html>", "unexpected answer.")]
    [InlineData(HttpStatusCode.OK, """{"Version":"1.0"}""", "unexpected answer.")]
    public async Task NegotiateVersionAsync_AnotherServer_ThrowsWithTheAddressAndItsSource(HttpStatusCode status, string answer, string reason)
    {
        // Arrange
        var options = new DockerEngineOptions();
        var endpoint = new EngineEndpoint(new Uri("tcp://localhost:8080"), "the environment variable DOCKER_HOST");
        using var client = new EngineClient(new FakeEngineHandler().Answer(HttpMethod.Get, "version", status, answer), options, endpoint);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => client.NegotiateVersionAsync(CancellationToken.None));

        // Assert
        Assert.Equal(status, exception.StatusCode);
        Assert.StartsWith($"Docker failed to tell its version: {reason}", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            ". The address tcp://localhost:8080 comes from the environment variable DOCKER_HOST.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Log_AnsweredRequests_HasMethodPathStatusAndDurationWithoutTheBody()
    {
        // Arrange
        var log = new ConcurrentQueue<string>();
        var request = new EngineRequest(HttpMethod.Post, "containers/create?name=db", "create container 'db'")
        {
            Content = new StringContent("PASSWORD=secret"),
        };
        using var client = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1"}""")
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.BadRequest, """{"message":"invalid variable PASSWORD=secret"}""")
            .CreateClient(new DockerEngineOptions { Log = log.Enqueue });

        // Act
        await client.SendAsync(request, CancellationToken.None);
        await Assert.ThrowsAsync<DockerException>(() => client.SendAsync(request, CancellationToken.None));

        // Assert
        Assert.Collection(
            log,
            line => Assert.Matches(@"^POST containers/create\?name=db: 201 \(\d+ ms\)$", line),
            line => Assert.Matches(@"^POST containers/create\?name=db: 400 \(\d+ ms\)$", line));
    }

    [Fact]
    public async Task Log_RequestsWithoutAnAnswer_HasTheReason()
    {
        // Arrange
        var log = new ConcurrentQueue<string>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        using var broken = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/start", (_, _) => throw new HttpRequestException("The pipe is closed."))
            .CreateClient(new DockerEngineOptions { Log = log.Enqueue });
        using var silent = Silent().CreateClient(new DockerEngineOptions { Log = log.Enqueue, RequestTimeout = TimeSpan.FromMilliseconds(500) });

        // Act
        await Assert.ThrowsAsync<DockerException>(() => broken.SendAsync(Start, CancellationToken.None));
        await Assert.ThrowsAsync<OperationCanceledException>(() => silent.SendAsync(Start, cancellation.Token));
        await Assert.ThrowsAsync<DockerException>(() => silent.OpenAsync(Start, CancellationToken.None));

        // Assert
        Assert.Collection(
            log,
            line => Assert.Matches(@"^POST containers/c1/start: The pipe is closed\. \(\d+ ms\)$", line),
            line => Assert.Matches(@"^POST containers/c1/start: cancelled \(\d+ ms\)$", line),
            line => Assert.Matches(@"^POST containers/c1/start: no answer within 0\.5 s \(DockerEngineOptions\.RequestTimeout\)\. \(\d{3,} ms\)$", line));
    }

    private static FakeEngineHandler Engine(string version) => new FakeEngineHandler()
        .Answer(HttpMethod.Get, "version", HttpStatusCode.OK, version)
        .Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.NoContent);

    private static FakeEngineHandler Silent() => new FakeEngineHandler().Answer(
        HttpMethod.Post,
        "containers/c1/start",
        async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent);
        });
}
