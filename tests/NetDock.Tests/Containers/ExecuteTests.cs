using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace NetDock.Tests.Containers;

public sealed class ExecuteTests
{
    private const string Finished = """{"Running":false,"ExitCode":3}""";

    private readonly FakeEngineHandler _handler = new();
    private readonly DockerContainer _container;

    public ExecuteTests()
    {
        _container = new DockerContainer(_handler.CreateEngine(), "c1", "db");
        _handler.Answer(HttpMethod.Post, "containers/c1/exec", HttpStatusCode.Created, """{"Id":"e1"}""");
    }

    [Fact]
    public async Task ExecuteAsync_CommandThatWritesToBothOutputs_ReturnsThemWithTheExitCode()
    {
        // Arrange
        var euro = Encoding.UTF8.GetBytes("€");
        Start(new PieceStream(
            Frame.Output("out 1\r\n"),
            Frame.Error("err 1\n"),
            Frame.Of(1, euro[..1]),
            Frame.Error("err 2"),
            Frame.Of(1, [.. euro[1..], (byte)'\n'])));
        _handler.Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.OK, Finished);

        // Act
        var result = await _container.ExecuteAsync(["sh", "-c", "echo \"$HOME\" 'це'"]);

        // Assert
        Assert.Equal(new ExecuteResult(3, "out 1\r\n€\n", "err 1\nerr 2"), result);
        Assert.Equal(["POST containers/c1/exec", "POST exec/e1/start", "GET exec/e1/json"], _handler.Requests.Select(r => r.ToString()));
        var expected = """{"AttachStdout":true,"AttachStderr":true,"Cmd":["sh","-c","echo \"$HOME\" 'це'"],"Env":[]}""";
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(_handler.Requests[0].Body!)), _handler.Requests[0].Body);
        Assert.Equal("{}", _handler.Requests[1].Body);
    }

    [Fact]
    public async Task ExecuteAsync_Options_AreInTheRequest()
    {
        // Arrange
        Start(new PieceStream());
        _handler.Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.OK, Finished);
        var options = new ExecuteOptions
        {
            User = "postgres:postgres",
            WorkingDirectory = "/var/lib",
            Environment = { ["PGPASSWORD"] = "a=b c", ["EMPTY"] = "" },
        };

        // Act
        await _container.ExecuteAsync(["psql"], options);

        // Assert
        const string expected =
            """
            {
                "AttachStdout": true, "AttachStderr": true, "Cmd": ["psql"],
                "User": "postgres:postgres", "WorkingDir": "/var/lib", "Env": ["PGPASSWORD=a=b c", "EMPTY="]
            }
            """;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(_handler.Requests[0].Body!)), _handler.Requests[0].Body);
    }

    [Theory]
    [InlineData("", "secret", "has an empty key")]
    [InlineData("TOKEN=secret", "", "has a key with '=' in it, which begins with 'TOKEN'")]
    [InlineData("TOKEN", null, "has no value for 'TOKEN'")]
    public async Task ExecuteAsync_ImpossibleEnvironment_ThrowsAndSendsNothing(string name, string? value, string problem)
    {
        // Arrange
        var options = new ExecuteOptions { Environment = { [name] = value! } };

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => _container.ExecuteAsync(["login"], options));

        // Assert
        Assert.StartsWith($"ExecuteOptions.Environment {problem}.", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_handler.Requests);
    }

    [Theory]
    [InlineData("", null, "User is empty")]
    [InlineData(null, " ", "WorkingDirectory is empty")]
    [InlineData(null, "tmp", "WorkingDirectory 'tmp' is no absolute path in a container")]
    public async Task ExecuteAsync_ImpossibleUserOrDirectory_ThrowsAndSendsNothing(string? user, string? directory, string problem)
    {
        // Arrange
        var options = new ExecuteOptions { User = user, WorkingDirectory = directory };

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => _container.ExecuteAsync(["id"], options));

        // Assert
        Assert.StartsWith($"ExecuteOptions.{problem}.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_ValuesOfTheEnvironment_AreNotInMessagesAndNotInTheLog()
    {
        // Arrange
        var log = new List<string>();
        var container = new DockerContainer(_handler.CreateEngine(new DockerEngineOptions { Log = log.Add }), "c1", "db");
        Start(new PieceStream());
        _handler
            .Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.OK, Finished)
            .Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.InternalServerError, """{"message":"no such exec"}""");
        var options = new ExecuteOptions { Environment = { ["TOKEN"] = "secret" } };

        // Act
        var result = await container.ExecuteAsync(["login"], options);
        var failure = Assert.Throws<DockerException>(result.EnsureSuccess);
        var refusal = await Assert.ThrowsAsync<DockerException>(() => container.ExecuteAsync(["login"], options));

        // Assert
        Assert.Equal(6, log.Count);
        Assert.All([.. log, $"{result}", $"{options}", $"{failure}", $"{refusal}"], t => Assert.DoesNotContain("secret", t, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_CommandRunsLongerThanItsOutputs_WaitsForItsEnd()
    {
        // Arrange
        Start(new PieceStream());
        _handler
            .Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.OK, """{"Running":true,"ExitCode":null}""")
            .Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.OK, """{"Running":true,"ExitCode":null}""")
            .Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.OK, Finished);

        // Act
        var result = await _container.ExecuteAsync(["sleep", "1"]);

        // Assert
        Assert.Equal(new ExecuteResult(3, "", ""), result);
    }

    [Fact]
    public async Task ExecuteAsync_LongerThanTheRequestTimeout_WaitsForTheEnd()
    {
        // Arrange
        var body = new Pipe();
        Start(body.Reader.AsStream());
        _handler.Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.OK, Finished);
        var engine = _handler.CreateEngine(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(500) });

        // Act
        var execution = new DockerContainer(engine, "c1", "db").ExecuteAsync(["backup"]);
        await Task.Delay(TimeSpan.FromSeconds(1));
        await body.Writer.WriteAsync(Frame.Output("done\n"));
        await body.Writer.CompleteAsync();

        // Assert
        Assert.Equal(new ExecuteResult(3, "done\n", ""), await execution.WaitAsync(Eventually.Limit));
    }

    [Fact]
    public async Task ExecuteAsync_EmptyCommand_ThrowsAndSendsNothing()
    {
        // Act
        await Assert.ThrowsAsync<ArgumentException>("command", () => _container.ExecuteAsync([]));

        // Assert
        Assert.Empty(_handler.Requests);
    }

    // For example a variable that is not set on this machine. Docker would take it for an empty string.
    [Fact]
    public async Task ExecuteAsync_NullInTheCommand_ThrowsWithoutTheOtherArguments()
    {
        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("command", () => _container.ExecuteAsync(["login", "secret", null!]));

        // Assert
        Assert.StartsWith("The command has a null in it.", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_handler.Requests);
    }

    [Theory]
    [InlineData("""{"Running":false,"ExitCode":null}""")]
    [InlineData("""{"Running":false}""")]
    public async Task ExecuteAsync_EngineKnowsNoExitCode_DoesNotTakeItForASuccess(string progress)
    {
        // Arrange
        Start(new PieceStream());
        _handler.Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.OK, progress);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _container.ExecuteAsync(["backup"]));

        // Assert
        Assert.Equal("Docker failed to run 'backup' in container 'db': the engine knows no exit code.", exception.Message);
    }

    [Fact]
    public async Task ExecuteAsync_ConnectionBreaksInsideTheOutput_ThrowsWithoutTheArguments()
    {
        // Arrange
        Start(new PieceStream(Frame.Output("cut")[..9]));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _container.ExecuteAsync(["login", "--password", "secret"]));

        // Assert
        Assert.Equal("Docker failed to run 'login' in container 'db': The output ended in the middle of a frame.", exception.Message);
    }

    [Fact]
    public async Task ExecuteAsync_ContainerDoesNotRun_Throws()
    {
        // Arrange
        var handler = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/c1/exec", HttpStatusCode.Conflict, """{"message":"container c1 is not running"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => new DockerContainer(handler.CreateEngine(), "c1", "db").ExecuteAsync(["true"]));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("Docker failed to run 'true' in container 'db': container c1 is not running", exception.Message);
    }

    [Fact]
    public async Task ExecuteAsync_Cancelled_EndsAtOnceAndClosesTheConnection()
    {
        // Arrange
        var body = new PieceStream(Frame.Output("started\n")) { StaysOpen = true };
        Start(body);
        using var cancellation = new CancellationTokenSource();

        // Act
        var execution = _container.ExecuteAsync(["sleep", "600"], cancellationToken: cancellation.Token);
        await body.Silence.WaitAsync(Eventually.Limit);
        await cancellation.CancelAsync();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(Eventually.Limit));
        Assert.True(body.IsDisposed);
    }

    [Fact]
    public void EnsureSuccess_ExitCodeZero_ReturnsTheResult()
    {
        // Arrange
        var result = new ExecuteResult(0, "done\n", "a warning\n");

        // Act
        var returned = result.EnsureSuccess();

        // Assert
        Assert.Same(result, returned);
    }

    [Theory]
    [InlineData("line 1\nline 2\n", "no license\n", "Standard output:\nline 1\nline 2\nStandard error:\nno license")]
    [InlineData("", "no license", "Standard output: empty\nStandard error:\nno license")]
    public void EnsureSuccess_OtherExitCode_ThrowsWithBothOutputs(string output, string error, string expected)
    {
        // Act
        var exception = Assert.Throws<DockerException>(() => new ExecuteResult(3, output, error).EnsureSuccess());

        // Assert
        Assert.Equal($"The command in the container ended with exit code 3.\n{expected}", exception.Message);
    }

    [Fact]
    public async Task EnsureSuccess_ResultOfAContainer_NamesTheProgramWithoutItsArguments()
    {
        // Arrange
        Start(new PieceStream(Frame.Error("no license\n")));
        _handler.Answer(HttpMethod.Get, "exec/e1/json", HttpStatusCode.OK, Finished);
        var result = await _container.ExecuteAsync(["login", "--password", "secret"]);

        // Act
        var exception = Assert.Throws<DockerException>(result.EnsureSuccess);

        // Assert
        Assert.Equal("'login' in container 'db' ended with exit code 3.\nStandard output: empty\nStandard error:\nno license", exception.Message);
    }

    [Fact]
    public void Equals_SameResultOfTwoCommands_IsEqualWithTheSameHashCode()
    {
        // Arrange
        var first = new ExecuteResult(3, "out", "err") { Command = "'login' in container 'db'" };
        var second = new ExecuteResult(3, "out", "err") { Command = "'backup' in container 'api'" };

        // Act & Assert
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    // The engine calls the multiplexed output of a command a raw stream.
    private void Start(Stream body) => _handler.Answer(
        HttpMethod.Post, "exec/e1/start", (_, _) => Task.FromResult(FakeEngineHandler.CreateResponse(body, "application/vnd.docker.raw-stream")));
}
