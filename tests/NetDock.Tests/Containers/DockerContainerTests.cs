using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Containers;

public sealed class DockerContainerTests
{
    private readonly FakeEngineHandler _handler = new();
    private readonly List<string> _log = [];
    private readonly List<DockerException> _cleanupFailures = [];
    private readonly DockerEngine _engine;
    private readonly DockerContainer _container;

    public static TheoryData<TimeSpan, string> PossibleTimeouts => new()
    {
        { TimeSpan.Zero, "?t=0" },
        { TimeSpan.FromTicks(1), "?t=1" },
        { TimeSpan.FromSeconds(5), "?t=5" },
        { TimeSpan.FromDays(49), "?t=4233600" },
        { Timeout.InfiniteTimeSpan, "?t=-1" },
    };

    public static TheoryData<TimeSpan> ImpossibleTimeouts =>
        [TimeSpan.FromSeconds(-1), TimeSpan.MinValue, TimeSpan.FromDays(49) + TimeSpan.FromTicks(1), TimeSpan.MaxValue];

    public DockerContainerTests()
    {
        _engine = _handler.CreateEngine(new DockerEngineOptions { Log = _log.Add, CleanupFailed = _cleanupFailures.Add });
        _container = new DockerContainer(_engine, "c1", "db", isCreator: true);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotModified)]
    public async Task StartAsync_StartedOrAlreadyRunning_Succeeds(HttpStatusCode status)
    {
        // Arrange
        _handler.Answer(HttpMethod.Post, "containers/c1/start", status);

        // Act
        await _container.StartAsync();

        // Assert
        Assert.Equal("POST containers/c1/start", Assert.Single(_handler.Requests).ToString());
    }

    [Fact]
    public async Task StartAsync_NoSuchContainer_Throws()
    {
        // Arrange
        _handler.Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.NotFound, """{"message":"No such container: c1"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _container.StartAsync());

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Docker failed to start container 'db': No such container: c1", exception.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotModified)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task StopAsync_StoppedOrGone_Succeeds(HttpStatusCode status)
    {
        // Arrange
        _handler.Answer(HttpMethod.Post, "containers/c1/stop", status);

        // Act
        await _container.StopAsync();

        // Assert
        Assert.Equal("POST containers/c1/stop", Assert.Single(_handler.Requests).ToString());
    }

    [Theory]
    [MemberData(nameof(PossibleTimeouts))]
    public async Task StopAsync_Timeout_IsSentInWholeSeconds(TimeSpan timeout, string query)
    {
        // Arrange
        _handler.Answer(HttpMethod.Post, "containers/c1/stop", HttpStatusCode.NoContent);

        // Act
        await _container.StopAsync(timeout);

        // Assert
        Assert.Equal(query, Assert.Single(_handler.Requests).Query);
    }

    [Theory]
    [MemberData(nameof(ImpossibleTimeouts))]
    public async Task StopAsync_TimeoutThatCannotBeMeasured_FailsAndSendsNothing(TimeSpan timeout)
    {
        // Act
        var stopping = _container.StopAsync(timeout);

        // Assert
        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>("timeout", () => stopping);
        Assert.StartsWith(
            "Zero kills the process at once. Any other timeout has to be more than zero and at most 49 days, or Timeout.InfiniteTimeSpan.",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Empty(_handler.Requests);
    }

    [Theory]
    [InlineData(30_000)]
    [InlineData(Timeout.Infinite)]
    public async Task StopAsync_ProcessNeedsMoreTimeThanARequest_Succeeds(int timeout)
    {
        // Arrange
        await using var engine = _handler.CreateEngine(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(100) });
        _handler.Answer(HttpMethod.Post, "containers/c1/stop", async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            return FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent);
        });

        // Act
        await new DockerContainer(engine, "c1", "db").StopAsync(TimeSpan.FromMilliseconds(timeout));

        // Assert
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task StopAsync_EngineDoesNotAnswer_GivesUpWhenBothTimesAreOver()
    {
        // Arrange
        await using var engine = _handler.CreateEngine(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(100) });
        _handler.Answer(HttpMethod.Post, "containers/c1/stop", (_, cancellationToken) => FakeContainer.StaySilentAsync(cancellationToken));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => new DockerContainer(engine, "c1", "db").StopAsync(TimeSpan.FromMilliseconds(200)));

        // Assert: the engine counts in whole seconds.
        Assert.Equal(
            "Docker failed to stop container 'db': no answer within 1.1 s (DockerEngineOptions.RequestTimeout and 1 s more). "
            + FakeEngineHandler.Source,
            exception.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task KillAsync_KilledNotRunningOrGone_Succeeds(HttpStatusCode status)
    {
        // Arrange
        _handler.Answer(HttpMethod.Post, "containers/c1/kill", status);

        // Act
        await _container.KillAsync();

        // Assert
        Assert.Equal("POST containers/c1/kill", Assert.Single(_handler.Requests).ToString());
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("unpause")]
    public async Task PauseAsync_EngineAccepts_SendsNothingElse(string action)
    {
        // Arrange
        _handler.Answer(HttpMethod.Post, $"containers/c1/{action}", HttpStatusCode.NoContent);

        // Act
        await ChangeAsync(action);

        // Assert
        Assert.Equal($"POST containers/c1/{action}", Assert.Single(_handler.Requests).ToString());
    }

    [Theory]
    [InlineData("pause", HttpStatusCode.Conflict, "paused")]
    [InlineData("unpause", HttpStatusCode.InternalServerError, "running")]
    public async Task PauseAsync_RefusedInTheWantedState_Succeeds(string action, HttpStatusCode refusal, string state)
    {
        // Arrange
        _handler
            .Answer(HttpMethod.Post, $"containers/c1/{action}", refusal)
            .Answer(HttpMethod.Get, "containers/c1/json", HttpStatusCode.OK, FakeEngineHandler.Inspection($$"""{"Status":"{{state}}"}"""));

        // Act
        await ChangeAsync(action);

        // Assert
        Assert.Equal([$"POST containers/c1/{action}", "GET containers/c1/json"], _handler.Requests.Select(r => r.ToString()));
    }

    [Theory]
    [InlineData("pause", HttpStatusCode.Conflict, "exited")]
    [InlineData("pause", HttpStatusCode.Conflict, "restarting")]
    [InlineData("pause", HttpStatusCode.InternalServerError, "running")]
    [InlineData("unpause", HttpStatusCode.InternalServerError, "exited")]
    [InlineData("unpause", HttpStatusCode.InternalServerError, "paused")]
    public async Task PauseAsync_RefusedInAnotherState_ThrowsTheReasonOfTheEngine(string action, HttpStatusCode refusal, string state)
    {
        // Arrange
        _handler
            .Answer(HttpMethod.Post, $"containers/c1/{action}", refusal, """{"message":"the reason"}""")
            .Answer(HttpMethod.Get, "containers/c1/json", HttpStatusCode.OK, FakeEngineHandler.Inspection($$"""{"Status":"{{state}}"}"""));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ChangeAsync(action));

        // Assert
        Assert.Equal(refusal, exception.StatusCode);
        Assert.Equal($"Docker failed to {action} container 'db': the reason", exception.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task RemoveAsync_RemovedOrGone_ForcesRemovalWithVolumes(HttpStatusCode status)
    {
        // Arrange
        _handler.Answer(HttpMethod.Delete, "containers/c1", status);

        // Act
        await _container.RemoveAsync();

        // Assert
        Assert.Equal("DELETE containers/c1?force=true&v=true", Assert.Single(_handler.Requests).ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"StatusCode":137}""")]
    [InlineData(HttpStatusCode.NotFound, """{"message":"No such container: c1"}""")]
    public async Task RemoveAsync_SomebodyElseIsRemovingIt_WaitsUntilItIsGone(HttpStatusCode status, string answer)
    {
        // Arrange
        _handler
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.Conflict)
            .Answer(HttpMethod.Post, "containers/c1/wait", status, answer);

        // Act
        await _container.RemoveAsync();

        // Assert
        Assert.Equal(
            ["DELETE containers/c1?force=true&v=true", "POST containers/c1/wait?condition=removed"], _handler.Requests.Select(r => r.ToString()));
    }

    [Fact]
    public async Task RemoveAsync_RemovalBySomebodyElseFails_TriesItself()
    {
        // Arrange
        _handler
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.Conflict)
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.NoContent)
            .Answer(HttpMethod.Post, "containers/c1/wait", HttpStatusCode.OK, """{"StatusCode":137,"Error":{"Message":"The device is busy"}}""");

        // Act
        await _container.RemoveAsync();

        // Assert
        Assert.Equal(["DELETE", "POST", "DELETE"], _handler.Requests.Select(r => r.Method.Method));
    }

    [Fact]
    public async Task DisposeAsync_RemovalFails_ReportsInsteadOfThrowing()
    {
        // Arrange
        _handler.Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.InternalServerError, """{"message":"The device is busy"}""");

        // Act
        await _container.DisposeAsync();

        // Assert
        var failure = Assert.Single(_cleanupFailures);
        Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);
        Assert.Equal("Docker failed to remove container 'db': The device is busy", failure.Message);
        Assert.Contains(failure.Message, _log);
    }

    [Fact]
    public async Task DisposeAsync_EngineAlreadyDisposed_ReportsWhichContainerStays()
    {
        // Arrange
        await _engine.DisposeAsync();

        // Act
        await _container.DisposeAsync();

        // Assert
        Assert.Equal("Docker failed to remove container 'db': the connection was disposed.", Assert.Single(_cleanupFailures).Message);
    }

    // For example at Ctrl+C, when the end of the program and a handler of the key both dispose the container.
    [Fact]
    public async Task DisposeAsync_SecondTimeAfterTheEngine_ReportsNothing()
    {
        // Arrange
        _handler.Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.NoContent);
        await _container.DisposeAsync();
        await _engine.DisposeAsync();

        // Act
        await _container.DisposeAsync();

        // Assert
        Assert.Empty(_cleanupFailures);
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task DisposeAsync_AnotherCallRemovesItAndThenTheEngineIsDisposed_ReportsNothing()
    {
        // Arrange: the second call is still waiting for the removal by the first one.
        var isRemoved = new TaskCompletionSource();
        _handler
            .Answer(HttpMethod.Delete, "containers/c1", async (_, _) =>
            {
                await isRemoved.Task;
                return FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent);
            })
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.Conflict)
            .Answer(HttpMethod.Post, "containers/c1/wait", (_, cancellationToken) => FakeContainer.StaySilentAsync(cancellationToken));
        var first = _container.DisposeAsync().AsTask();
        var second = _container.DisposeAsync().AsTask();
        await Eventually.IsTrueAsync("the second call waits", () => _handler.Requests.Count == 3);

        // Act
        isRemoved.SetResult();
        await first;
        await _engine.DisposeAsync();
        await second.WaitAsync(Eventually.Limit);

        // Assert
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_AlreadyGone_ReportsNothing()
    {
        // Arrange
        _handler.Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.NotFound, """{"message":"No such container: c1"}""");

        // Act
        await _container.DisposeAsync();

        // Assert
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_ContainerOfSomebodyElse_LeavesItAlone()
    {
        // Arrange
        _handler.Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.NoContent);
        var container = new DockerContainer(_engine, "c1", "db");

        // Act
        await container.DisposeAsync();
        var afterDisposal = _handler.Requests.Count;
        await container.RemoveAsync();

        // Assert
        Assert.Equal(0, afterDisposal);
        Assert.Single(_handler.Requests);
    }

    private Task ChangeAsync(string action) => action == "pause" ? _container.PauseAsync() : _container.UnpauseAsync();
}
