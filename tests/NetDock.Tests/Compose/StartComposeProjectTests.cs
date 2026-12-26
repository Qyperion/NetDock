using NetDock.Compose;
using NetDock.Tests.Fakes;

using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NetDock.Tests.Compose;

public sealed class StartComposeProjectTests : IDisposable
{
    private readonly FakeDocker _docker = new FakeDocker().With("compose.yaml").With("test.yaml");
    private readonly FakeEngineHandler _handler = new();
    private readonly FakeClock _clock = new();
    private readonly ConcurrentQueue<string> _log = [];
    private readonly ConcurrentQueue<DockerException> _cleanupFailures = [];
    private readonly DockerEngine _engine;

    public StartComposeProjectTests() => _engine = _docker.CreateEngine(
        new DockerEngineOptions { Log = _log.Enqueue, CleanupFailed = _cleanupFailures.Enqueue }, _handler, _clock);

    // The program in place of the command needs its directory as the last argument, so here it is the last service.
    private ComposeOptions Options => new() { Files = [InDirectory("compose.yaml")], Services = [_docker.DirectoryPath] };

    public void Dispose() => _docker.Dispose();

    [Fact]
    public async Task StartComposeProjectAsync_AllOptions_AreOnTheCommandLineAndVariablesInItsEnvironment()
    {
        // Arrange
        _handler.AnswerProject().AcceptName();
        var options = new ComposeOptions
        {
            Files = [InDirectory("compose.yaml"), Path.GetRelativePath(Environment.CurrentDirectory, InDirectory("test.yaml"))],
            ProjectName = "orders",
            Services = ["web", _docker.DirectoryPath],
            Environment = { ["TAG"] = "nightly", ["EMPTY"] = "" },
            SecretEnvironment = { ["PASSWORD"] = "s3cret" },
            Build = true,
        };

        // Act
        var project = await _engine.StartComposeProjectAsync(options);

        // Assert
        Assert.Equal("orders", project.Name);
        var call = Assert.Single(_docker.Calls);
        string[] expected =
        [
            "compose", "--project-name", "orders", "--progress", "plain", "--file", InDirectory("compose.yaml"), "--file", InDirectory("test.yaml"),
            "up", "--detach", "--build", "--", "web", _docker.DirectoryPath,
        ];
        Assert.Equal(expected, call.Arguments);
        Assert.Equal(
            new Dictionary<string, string?> { ["TAG"] = "nightly", ["EMPTY"] = "", ["PASSWORD"] = "s3cret" }, call.ChangedVariables);
        Assert.DoesNotContain(_log, l => l.Contains("nightly") || l.Contains("s3cret"));
        Assert.Empty(_handler.Removals());
    }

    // With the name of its directory, which Compose takes otherwise, a project would be that of the developer.
    [Fact]
    public async Task StartComposeProjectAsync_NoProjectName_GivesEveryCallANewOne()
    {
        // Act
        var first = await _engine.StartComposeProjectAsync(Options);
        var second = await _engine.StartComposeProjectAsync(Options);

        // Assert
        Assert.NotEqual(first.Name, second.Name);
        Assert.All([first, second], p => Assert.Matches("^netdock-[0-9a-f]{12}$", p.Name));
        Assert.Equal(new[] { first.Name, second.Name }.Order(), _docker.Calls.Select(c => c.ArgumentAfter("--project-name")).Order());
        Assert.All(_docker.Calls, c => Assert.DoesNotContain("--build", c.Arguments));
        Assert.Empty(_handler.Requests);
    }

    public static TheoryData<string, string[], string[], string[], string[]> Existing => new()
    {
        { "container 'orders-web-1', container 'orders-db-1'", ["orders-web-1", "orders-db-1"], [], [], [] },
        { "network 'orders_default'", [], ["orders_default"], [], [] },
        // What "docker compose down" leaves: the data of the developer.
        { "volume 'orders_data', image 'orders-web:latest'", [], [], ["orders_data"], [ProjectAnswers.BuiltImage] },
    };

    [Theory]
    [MemberData(nameof(Existing))]
    public async Task StartComposeProjectAsync_NameOfAnExistingProject_ThrowsAndTouchesNothing(
        string parts, string[] containers, string[] networks, string[] volumes, string[] images)
    {
        // Arrange
        _handler.AnswerProject(containers, networks, volumes, images);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" }));

        // Assert
        Assert.Equal(
            $"Docker failed to start Compose project 'orders': there is one with this name already. It has {parts}. "
            + "Set ComposeOptions.ReplaceExisting to remove it with its data, or leave out ComposeOptions.ProjectName to get a new name.",
            exception.Message);
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.All(_handler.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Empty(_docker.Calls);
    }

    // Two starts at the same time both find nothing with the name. The one that fails would remove the project of the other.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartComposeProjectAsync_AnotherStartHasJustTakenTheName_ThrowsAndTouchesNothing(bool replaceExisting)
    {
        // Arrange
        _handler.AnswerProject().Answer(HttpMethod.Post, "volumes/create", HttpStatusCode.Created, """{"Name":"orders_netdock","Labels":{"a":"b"}}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _engine.StartComposeProjectAsync(Options with { ProjectName = "orders", ReplaceExisting = replaceExisting }));

        // Assert
        Assert.Equal("Docker failed to start Compose project 'orders': another start has just taken this name.", exception.Message);
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Empty(_handler.Removals());
        Assert.Empty(_docker.Calls);
    }

    [Fact]
    public async Task StartComposeProjectAsync_ProjectName_IsTakenByAVolumeOfTheProject()
    {
        // Arrange
        _handler.AnswerProject().AcceptName();

        // Act
        await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" });

        // Assert
        var body = JsonNode.Parse(Assert.Single(_handler.Requests, r => r.Method == HttpMethod.Post).Body!)!;
        Assert.Equal("orders_netdock", (string?)body["Name"]);
        Assert.Equal("orders", (string?)body["Labels"]!["com.docker.compose.project"]);
    }

    [Fact]
    public async Task StartComposeProjectAsync_ReplaceExisting_RemovesItBeforeTheStart()
    {
        // Arrange
        string[] parts = ["containers/id-of-orders-web-1", "networks/id-of-orders_default", "volumes/orders_data", "images/orders-web:latest"];
        _handler.AnswerProject(["orders-web-1"], ["orders_default"], ["orders_data"], [ProjectAnswers.BuiltImage]).AcceptName();
        var startedTooEarly = false;
        foreach (var part in parts)
        {
            _handler.Answer(HttpMethod.Delete, part, (_, _) =>
            {
                startedTooEarly |= _docker.Calls.Count > 0;
                return Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent));
            });
        }

        // Act
        await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders", ReplaceExisting = true });

        // Assert
        Assert.Equal(parts.Order(), _handler.Removals().Order());
        Assert.False(startedTooEarly);
        Assert.Single(_docker.Calls);
    }

    // It creates its volumes first. If they were removed then, they would come back with its containers, but without the label by which they
    // are found.
    [Fact]
    public async Task StartComposeProjectAsync_ReplacedProjectIsStillStarting_WaitsUntilNoMoreComes()
    {
        // Arrange
        _handler
            .AnswerProject(volumes: ["orders_data"])
            .AnswerProject(volumes: ["orders_data"])
            .AnswerProject(volumes: ["orders_data"])
            .AnswerProject(["orders-web-1"], volumes: ["orders_data"])
            .AcceptName()
            .AnswerRemovals("containers/id-of-orders-web-1", "volumes/orders_data");

        // Act
        await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders", ReplaceExisting = true });

        // Assert
        Assert.Equal(["containers/id-of-orders-web-1", "volumes/orders_data"], _handler.Removals());
        Assert.Equal(TimeSpan.FromSeconds(3), _clock.Time);
    }

    // A third start has replaced the project, so the number of its parts is the same as before.
    [Fact]
    public async Task StartComposeProjectAsync_AnotherStartReplacesTheProjectWhileItWaits_WaitsForThatOneToo()
    {
        // Arrange
        _handler
            .AnswerProject(networks: ["old"])
            .AnswerProject(networks: ["old"])
            .AnswerProject(networks: ["old"])
            .AnswerProject(networks: ["old"])
            .AnswerProject(networks: ["new"])
            .AcceptName()
            .AnswerRemovals("networks/id-of-new");

        // Act
        await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders", ReplaceExisting = true });

        // Assert
        Assert.Equal(["networks/id-of-new"], _handler.Removals());
        Assert.Equal(TimeSpan.FromSeconds(3.5), _clock.Time);
    }

    // Both have found what a killed run has left. The name then belongs to the faster one, and so does what has the names of the rest. A
    // project of the docker command has no volume that holds its name.
    [Theory]
    [InlineData(true, "containers/id-of-orders-web-1", new[] { "containers/id-of-orders-web-1" })]
    [InlineData(false, "containers/id-of-orders-web-1", new[] { "containers/id-of-orders-web-1" })]
    [InlineData(true, "networks/id-of-orders_default", new[] { "containers/id-of-orders-web-1", "networks/id-of-orders_default", "volumes/orders_data" })]
    [InlineData(false, "networks/id-of-orders_default", new[] { "containers/id-of-orders-web-1", "networks/id-of-orders_default", "volumes/orders_data" })]
    public async Task StartComposeProjectAsync_AnotherStartReplacesTheSameProjectFaster_ThrowsAndLeavesThatAlone(
        bool isOfLibrary, string during, string[] removals)
    {
        // Arrange
        var nameHolder = isOfLibrary ? """{"Name":"orders_netdock"}""" : "{}";
        _handler
            .AnswerProject(["orders-web-1"], ["orders_default"], isOfLibrary ? ["orders_data", "orders_netdock"] : ["orders_data"])
            .Answer(HttpMethod.Get, "volumes/orders_netdock", (_, _) => Answer(HttpStatusCode.OK))
            .Answer(HttpMethod.Post, "volumes/create", (_, _) => Answer(HttpStatusCode.Created));
        foreach (var part in new[] { "containers/id-of-orders-web-1", "networks/id-of-orders_default", "volumes/orders_data", "volumes/orders_netdock" })
        {
            _handler.Answer(HttpMethod.Delete, part, (_, _) =>
            {
                if (part == during)
                    nameHolder = """{"Name":"orders_netdock","Labels":{"io.github.qyperion.netdock.creation":"of the other start"}}""";
                return Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent));
            });
        }

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _engine.StartComposeProjectAsync(Options with { ProjectName = "orders", ReplaceExisting = true }));

        // Assert
        Assert.Equal("Docker failed to start Compose project 'orders': another start has just taken this name.", exception.Message);
        Assert.Equal(removals, _handler.Removals().Order());
        Assert.Empty(_docker.Calls);

        Task<HttpResponseMessage> Answer(HttpStatusCode status) => Task.FromResult(FakeEngineHandler.CreateResponse(status, nameHolder));
    }

    [Fact]
    public async Task StartComposeProjectAsync_FailedCommand_ThrowsItsOutputWithoutValuesAndRemovesWhatItCreated()
    {
        // Arrange
        _docker.With("error.txt", " Container orders-web-1  Error\nno user t0ken\n").With("exit-code.txt", "1");
        _handler
            .AnswerProject()
            .AcceptName()
            .AnswerProject(["orders-web-1"], ["orders_default"], ["orders_netdock"])
            .AnswerStates("orders-web-1")
            .AnswerRemovals("containers/id-of-orders-web-1", "networks/id-of-orders_default", "volumes/orders_netdock");
        var options = Options with { ProjectName = "orders", SecretEnvironment = new Dictionary<string, string> { ["USER_TOKEN"] = "t0ken" } };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(options));

        // Assert
        Assert.Equal(
            "Docker failed to start Compose project 'orders': exit code 1.\n Container orders-web-1  Error\nno user ***", exception.Message);
        Assert.Equal(["containers/id-of-orders-web-1", "networks/id-of-orders_default", "volumes/orders_netdock"], _handler.Removals().Order());
        Assert.Empty(_cleanupFailures);
    }

    // With ReplaceExisting another run can take the name at any time. What has it then belongs to that run.
    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    public async Task StartComposeProjectAsync_AnotherStartReplacesTheProjectMeanwhile_ThrowsAndRemovesNothing(string exitCode)
    {
        // Arrange
        _docker.With("error.txt", "No such container: 87d34f39").With("exit-code.txt", exitCode);
        _handler
            .AnswerProject()
            .AcceptName(isReplaced: () => true)
            .AnswerProject(["orders-web-1"], ["orders_default"], ["orders_netdock"])
            .AnswerStates("orders-web-1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" }));

        // Assert
        Assert.StartsWith(
            "Docker failed to start Compose project 'orders': another start has replaced it meanwhile.", exception.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Empty(_handler.Removals());
        Assert.Empty(_cleanupFailures);
        Assert.Equal(TimeSpan.Zero, _clock.Time);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveAsync_AnotherStartHasReplacedTheProject_LeavesThatAlone(bool isDisposed)
    {
        // Arrange
        var isReplaced = false;
        _handler.AnswerProject().AcceptName(() => isReplaced).AnswerProject(["orders-web-1"], volumes: ["orders_data", "orders_netdock"]);
        var project = await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" });
        isReplaced = true;

        // Act
        await (isDisposed ? project.DisposeAsync().AsTask() : project.RemoveAsync());

        // Assert
        Assert.Empty(_handler.Removals());
        Assert.Empty(_cleanupFailures);
    }

    // Both wait until the same containers are gone. Then the other start takes the name, while this call still removes the rest.
    [Theory]
    [InlineData("containers/id-of-orders-web-1", new[] { "containers/id-of-orders-web-1" })]
    [InlineData("networks/id-of-orders_default", new[] { "containers/id-of-orders-web-1", "networks/id-of-orders_default", "volumes/orders_data" })]
    public async Task RemoveAsync_AnotherStartTakesTheNameMeanwhile_LeavesItsVolume(string during, string[] removals)
    {
        // Arrange
        var isReplaced = false;
        _handler.AnswerProject().AcceptName(() => isReplaced).AnswerProject(["orders-web-1"], ["orders_default"], ["orders_data", "orders_netdock"]);
        foreach (var part in new[] { "containers/id-of-orders-web-1", "networks/id-of-orders_default", "volumes/orders_data", "volumes/orders_netdock" })
        {
            _handler.Answer(HttpMethod.Delete, part, (_, _) =>
            {
                isReplaced |= part == during;
                return Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent));
            });
        }

        var project = await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" });

        // Act
        await project.RemoveAsync();

        // Assert
        Assert.Equal(removals, _handler.Removals().Order());
    }

    // Otherwise a test of the replaced run would stop or change the containers of the other one.
    [Fact]
    public async Task GetContainerAsync_AnotherStartHasReplacedTheProject_Throws()
    {
        // Arrange
        var isReplaced = false;
        _handler.AnswerProject().AcceptName(() => isReplaced);
        var project = await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" });
        isReplaced = true;

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => project.GetContainerAsync("web"));

        // Assert
        Assert.Equal("Docker failed to find service 'web' of Compose project 'orders': another start has replaced the project.", exception.Message);
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
    }

    // The first request is about a volume of which the caller knows nothing.
    [Fact]
    public async Task GetContainerAsync_EngineFails_SaysThatItDidNotFindTheService()
    {
        // Arrange
        var status = HttpStatusCode.OK;
        _handler
            .AnswerProject()
            .Answer(HttpMethod.Post, "volumes/create", (request, _) => Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.Created, request.Body!)))
            .Answer(HttpMethod.Get, "volumes/orders_netdock", (_, _) => Task.FromResult(
                FakeEngineHandler.CreateResponse(status, """{"message":"out of order"}""")));
        var project = await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" });
        status = HttpStatusCode.InternalServerError;

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => project.GetContainerAsync("web"));

        // Assert
        Assert.Equal("Docker failed to find service 'web' of Compose project 'orders': out of order", exception.Message);
    }

    // Somebody has removed the volume, for example "docker volume prune --all". That is no other start.
    [Fact]
    public async Task RemoveAsync_VolumeThatHoldsTheNameIsGone_RemovesTheProject()
    {
        // Arrange
        _handler
            .AnswerProject()
            .Answer(HttpMethod.Post, "volumes/create", (request, _) => Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.Created, request.Body!)))
            .Answer(HttpMethod.Get, "volumes/orders_netdock", HttpStatusCode.NotFound, """{"message":"no such volume"}""")
            .AnswerProject(["orders-web-1"])
            .AnswerRemovals("containers/id-of-orders-web-1");
        var project = await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" });

        // Act
        await project.RemoveAsync();

        // Assert
        Assert.Equal(["containers/id-of-orders-web-1"], _handler.Removals());
    }

    // It tells whose the project is, so it stays until everything else is gone. The next attempt would otherwise take the rest for that of
    // another start.
    [Fact]
    public async Task RemoveAsync_NetworkIsStillInUse_KeepsTheVolumeThatHoldsTheName()
    {
        // Arrange
        _handler
            .AnswerProject()
            .AcceptName()
            .AnswerProject(networks: ["orders_default"], volumes: ["orders_netdock", "orders_data"])
            .Answer(HttpMethod.Delete, "networks/id-of-orders_default", HttpStatusCode.Forbidden, """{"message":"network has active endpoints"}""")
            .Answer(HttpMethod.Delete, "networks/id-of-orders_default", HttpStatusCode.NoContent)
            .AnswerRemovals("volumes/orders_data", "volumes/orders_netdock");
        var project = await _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" });

        // Act
        await Assert.ThrowsAsync<DockerException>(() => project.RemoveAsync());
        var first = _handler.Removals();
        await project.RemoveAsync();

        // Assert
        Assert.Equal(["networks/id-of-orders_default", "volumes/orders_data"], first.Order());
        Assert.Equal("volumes/orders_netdock", _handler.Removals()[^1]);
    }

    // Compose only says that the container has failed. Its log says why, and removing the container takes that away.
    [Fact]
    public async Task StartComposeProjectAsync_ContainersHaveFailed_ThrowsWithTheEndOfTheirLogs()
    {
        // Arrange
        _docker.With("error.txt", "dependency failed to start: container db-1 exited (3)\n").With("exit-code.txt", "1");
        _handler.AnswerProject(["db-1", "job-1", "cache-1", "web-1", "queue-1", "mail-1"]);
        AnswerContainer("db-1", """{"Status":"exited","ExitCode":3,"StartedAt":"2026-05-01T10:00:02Z","FinishedAt":"2026-05-01T10:00:03Z"}""");
        AnswerContainer("job-1", """{"Status":"exited","ExitCode":0,"StartedAt":"2026-05-01T10:00:02Z","FinishedAt":"2026-05-01T10:00:03Z"}""");
        AnswerContainer("cache-1", """{"Status":"running","StartedAt":"2026-05-01T10:00:02Z","Health":{"Status":"unhealthy"}}""");
        AnswerContainer("web-1", """{"Status":"created"}""");
        // A restart policy has started these again, so there is no exit code, and the last run may not have written anything yet.
        AnswerContainer("queue-1", """{"Status":"restarting","StartedAt":"2026-05-01T10:00:02Z","FinishedAt":"2026-05-01T10:00:03Z"}""");
        AnswerContainer("mail-1", """{"Status":"running","StartedAt":"2026-05-01T10:00:04Z","FinishedAt":"2026-05-01T10:00:03Z"}""");
        var options = Options with { SecretEnvironment = new Dictionary<string, string> { ["PASSWORD"] = "s3cret" } };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(options));

        // Assert
        Assert.EndsWith(
            """
            : exit code 1.
            dependency failed to start: container db-1 exited (3)
            Container 'db-1':
            State: Exited, exit code 3
            End of its log:
            db-1 refuses ***
            Container 'cache-1':
            State: Running, health check Unhealthy
            End of its log:
            cache-1 refuses ***
            Container 'queue-1':
            State: Restarting
            End of its log:
            queue-1 refuses ***
            Container 'mail-1':
            State: Running
            End of its log:
            mail-1 refuses ***
            """,
            exception.Message,
            StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
        Assert.DoesNotContain(_handler.Requests, r => r.Path is "containers/id-of-queue-1/logs" or "containers/id-of-mail-1/logs" && r.Query.Contains("since"));
        Assert.Equal(6, _handler.Removals().Length);

        void AnswerContainer(string name, string state) => _handler
            .Answer(HttpMethod.Get, $"containers/id-of-{name}/json", HttpStatusCode.OK, FakeEngineHandler.Inspection(state))
            .Answer(HttpMethod.Get, $"containers/id-of-{name}/logs", (_, _) => Task.FromResult(FakeEngineHandler.CreateResponse(
                new PieceStream(Frame.Output($"{name} refuses s3cret\n")), "application/vnd.docker.multiplexed-stream")))
            .AnswerRemovals($"containers/id-of-{name}");
    }

    [Fact]
    public async Task StartComposeProjectAsync_EngineTellsNothingAboutAContainer_ThrowsTheFailureAndRemovesAllTheSame()
    {
        // Arrange
        _docker.With("error.txt", "no such service").With("exit-code.txt", "1");
        _handler
            .AnswerProject(["web-1"])
            .Answer(HttpMethod.Get, "containers/id-of-web-1/json", HttpStatusCode.NotFound, """{"message":"No such container"}""")
            .AnswerRemovals("containers/id-of-web-1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(Options));

        // Assert
        Assert.EndsWith("exit code 1.\nno such service", exception.Message, StringComparison.Ordinal);
        Assert.Equal(["containers/id-of-web-1"], _handler.Removals());
        Assert.Empty(_cleanupFailures);
    }

    // Compose leaves at the first error, and the engine goes on with the containers for which it was asked at that moment.
    [Fact]
    public async Task StartComposeProjectAsync_ContainersComeAfterTheFailure_RemovesOnlyWhenNoMoreCome()
    {
        // Arrange
        _docker.With("exit-code.txt", "1");
        _handler
            .AnswerProject(["web-1"], volumes: ["data"])
            .AnswerProject(["web-1"], volumes: ["data"])
            .AnswerProject(["web-1", "db-1"], volumes: ["data"])
            .AnswerProject(["web-1", "db-1", "cache-1"], volumes: ["data"])
            .AnswerStates("web-1")
            .AnswerRemovals("containers/id-of-web-1", "containers/id-of-db-1", "containers/id-of-cache-1", "volumes/data");

        // Act
        await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(Options));

        // Assert
        Assert.Equal(["containers/id-of-cache-1", "containers/id-of-db-1", "containers/id-of-web-1", "volumes/data"], _handler.Removals().Order());
        Assert.Equal(TimeSpan.FromSeconds(3), _clock.Time);
    }

    // On a busy machine it takes seconds until the first one comes.
    [Fact]
    public async Task StartComposeProjectAsync_AnnouncedContainerComesLate_WaitsForItAndRemovesIt()
    {
        // Arrange
        _docker.With("error.txt", " Container orders-web-1  Creating\n").With("exit-code.txt", "1");
        AnswerNothingFor(TimeSpan.FromSeconds(5));
        _handler.AnswerProject(["orders-web-1"]).AnswerRemovals("containers/id-of-orders-web-1");

        // Act
        await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(Options));

        // Assert
        Assert.Equal(["containers/id-of-orders-web-1"], _handler.Removals());
    }

    // The engine gives up some of them, because nobody waits for its answer any more.
    [Fact]
    public async Task StartComposeProjectAsync_AnnouncedContainerNeverComes_GivesUpAfterSixSeconds()
    {
        // Arrange
        _docker.With("error.txt", " Container orders-web-1  Creating\n").With("exit-code.txt", "1");
        _handler.AnswerProject();

        // Act
        await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(Options));

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(6), _clock.Time);
    }

    // The engine creates one network after the other, for all commands together, so this can take long.
    [Fact]
    public async Task StartComposeProjectAsync_AnnouncedNetworkComesLate_WaitsForItAndRemovesIt()
    {
        // Arrange
        _docker.With("error.txt", " Network orders_default  Creating\n").With("exit-code.txt", "1");
        AnswerNothingFor(TimeSpan.FromSeconds(12));
        _handler.AnswerProject(networks: ["orders_default"]).AnswerRemovals("networks/id-of-orders_default");

        // Act
        await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(Options));

        // Assert
        Assert.Equal(["networks/id-of-orders_default"], _handler.Removals());
    }

    [Fact]
    public async Task StartComposeProjectAsync_AnnouncedNetworkNeverComes_GivesUpAfterHalfAMinute()
    {
        // Arrange
        _docker.With("error.txt", " Network orders_default  Creating\n").With("exit-code.txt", "1");
        _handler.AnswerProject();

        // Act
        await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(Options));

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(30), _clock.Time);
    }

    [Fact]
    public async Task StartComposeProjectAsync_ComposeWarns_LogHasTheWarningWithoutSecrets()
    {
        // Arrange
        _docker.With("error.txt", "time=\"2026-05-01T10:00:00Z\" level=warning msg=\"volume t0ken already exists\"\n");
        var options = Options with
        {
            // A value that is no secret stays readable, however often it stands in the text.
            Environment = new Dictionary<string, string> { ["STEP"] = "0", ["TAG"] = "volume" },
            SecretEnvironment = new Dictionary<string, string> { ["TOKEN"] = "t0ken" },
        };

        // Act
        await _engine.StartComposeProjectAsync(options);

        // Assert
        Assert.Equal("time=\"2026-05-01T10:00:00Z\" level=warning msg=\"volume *** already exists\"", _log.Last());
    }

    // For example a forgotten password. The builds of other services can write hundreds of lines before something fails because of it.
    [Theory]
    [InlineData(200)]
    [InlineData(2)]
    public async Task StartComposeProjectAsync_ComposeWarnsBeforeTheFailure_ThrowsWithTheWarningOnce(int lines)
    {
        // Arrange
        const string warning = "time=\"2026-05-01T10:00:00Z\" level=warning msg=\"The \\\"DB_PASSWORD\\\" variable is not set.\"";
        _docker.With("error.txt", $"{warning}\n{warning}\n{string.Concat(Enumerable.Repeat("building\n", lines))}").With("exit-code.txt", "1");
        _handler.AnswerProject();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(Options));

        // Assert
        Assert.Contains($": exit code 1.\n{warning}\n", exception.Message, StringComparison.Ordinal);
        Assert.Equal(lines > 100 ? 1 : 2, exception.Message.Split(warning).Length - 1);
        Assert.EndsWith("\nbuilding", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartComposeProjectAsync_Cancelled_RemovesWhatTheCommandCreated()
    {
        // Arrange
        _docker.With("error.txt", "time=\"2026-05-01T10:00:00Z\" level=warning msg=\"The variable is not set.\"\n").With("hang");
        _handler.AnswerProject(["web-1"]).AnswerRemovals("containers/id-of-web-1");
        using var cancellation = new CancellationTokenSource();
        var start = _engine.StartComposeProjectAsync(Options, cancellation.Token);
        await _docker.WaitForItsProcessesAsync();

        // Act
        cancellation.Cancel();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(["containers/id-of-web-1"], _handler.Removals());
        Assert.Empty(_cleanupFailures);
    }

    // Nobody knows whether the engine has created the volume by then, and the name would stay taken.
    [Fact]
    public async Task StartComposeProjectAsync_CancelledWhileItTakesTheName_ReleasesTheName()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var volume = "";
        _handler
            .AnswerProject()
            .Answer(HttpMethod.Post, "volumes/create", async (request, cancellationToken) =>
            {
                await cancellation.CancelAsync();
                cancellationToken.ThrowIfCancellationRequested();
                return FakeEngineHandler.CreateResponse(HttpStatusCode.Created, volume = request.Body!);
            })
            .Answer(HttpMethod.Get, "volumes/orders_netdock", (_, _) => Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.OK, volume)))
            .AnswerProject(volumes: ["orders_netdock"])
            .AnswerRemovals("volumes/orders_netdock");

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" }, cancellation.Token));

        // Assert
        Assert.Equal(["volumes/orders_netdock"], _handler.Removals());
        Assert.Empty(_docker.Calls);
    }

    [Fact]
    public async Task StartComposeProjectAsync_CancelledBefore_StartsNothingAndLooksForNothing()
    {
        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _engine.StartComposeProjectAsync(Options, new CancellationToken(canceled: true)));

        // Assert
        Assert.Empty(_docker.Calls);
        Assert.Empty(_handler.Requests);
    }

    // The name that the library chose tells nobody which project failed.
    [Fact]
    public async Task StartComposeProjectAsync_CannotRemoveWhatTheCommandCreated_ThrowsItsFailureAndReportsTheOther()
    {
        // Arrange
        _docker.With("error.txt", "no such service").With("exit-code.txt", "1");
        _handler
            .AnswerProject(networks: ["orders_default"])
            .Answer(HttpMethod.Delete, "networks/id-of-orders_default", HttpStatusCode.Forbidden, """{"message":"network has active endpoints"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(Options));

        // Assert
        Assert.Matches(
            $"^Docker failed to start Compose project 'netdock-[0-9a-f]{{12}}' of '{Regex.Escape(InDirectory("compose.yaml"))}': exit code 1.\nno such service$",
            exception.Message);
        Assert.Equal(
            "Docker failed to remove network 'orders_default': network has active endpoints", Assert.Single(_cleanupFailures).Message);
    }

    [Fact]
    public async Task DisposeAsync_ProjectIsStarting_StopsTheCommandAndTellsThatThingsMayBeLeft()
    {
        // Arrange
        _docker.With("hang");
        var start = _engine.StartComposeProjectAsync(Options with { Files = [InDirectory("test.yaml")] });
        await _docker.WaitForItsProcessesAsync();

        // Act
        await _engine.DisposeAsync();
        var exception = await Assert.ThrowsAsync<DockerException>(() => start.WaitAsync(Eventually.Limit));

        // Assert
        Assert.StartsWith("Docker failed to start Compose project 'netdock-", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith("test.yaml': the connection was disposed.", exception.Message, StringComparison.Ordinal);
        Assert.Equal(
            exception.Message.Replace("start Compose", "list the containers of Compose"), Assert.Single(_cleanupFailures).Message);
    }

    // The words of the docker command, of version 23 as of version 29.
    [Fact]
    public async Task StartComposeProjectAsync_CommandWithoutTheComposePlugin_ThrowsAndSaysSo()
    {
        // Arrange
        _docker.With("error.txt", "unknown flag: --project-name\nSee 'docker --help'.\n").With("exit-code.txt", "125");
        _handler.AnswerProject().AcceptName().AnswerProject(volumes: ["orders_netdock"]).AnswerRemovals("volumes/orders_netdock");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.StartComposeProjectAsync(Options with { ProjectName = "orders" }));

        // Assert
        Assert.Equal("Docker failed to start Compose project 'orders': the 'docker' command has no 'compose' plugin.", exception.Message);
        Assert.Equal(["volumes/orders_netdock"], _handler.Removals());
    }

    public static TheoryData<ComposeOptions, string> Impossible => new()
    {
        { new() { Files = [] }, "Files is empty." },
        { new() { Files = [""] }, "Files has an empty path." },
        { new() { Files = ["no such file.yaml"] }, $"Files has the path '{Path.GetFullPath("no such file.yaml")}', where there is no file." },
        { new() { Files = [AppContext.BaseDirectory] }, $"Files has the path '{AppContext.BaseDirectory}', where there is no file." },
        { WithName(""), $"ProjectName '' {MalformedName}" },
        { WithName("Orders"), $"ProjectName 'Orders' {MalformedName}" },
        { WithName("orders.api"), $"ProjectName 'orders.api' {MalformedName}" },
        { WithName("-orders"), $"ProjectName '-orders' {MalformedName}" },
        { new() { Files = [ThisAssembly], ReplaceExisting = true }, "ReplaceExisting needs ComposeOptions.ProjectName." },
        { new() { Files = [ThisAssembly], Services = ["web", null!] }, "Services has a null in it." },
        { WithVariable(""), "Environment has an empty key." },
        { WithVariable("TOKEN=t0ken"), "Environment has a key with '=' in it, which begins with 'TOKEN'." },
        { WithVariable("TAG", value: null), "Environment has no value for 'TAG'." },
        { WithVariable("COMPOSE_FILE"), "Environment has the key 'COMPOSE_FILE', which Compose ignores here. Use ComposeOptions.Files." },
        {
            WithVariable("COMPOSE_PROJECT_NAME"),
            "Environment has the key 'COMPOSE_PROJECT_NAME', which Compose ignores here. Use ComposeOptions.ProjectName."
        },
        {
            WithVariable("DOCKER_HOST"),
            "Environment has the key 'DOCKER_HOST'. The docker command gets it as an environment variable, and the library sets or removes this "
            + "one itself."
        },
        { new() { Files = [ThisAssembly], SecretEnvironment = { ["PASSWORD"] = null! } }, "SecretEnvironment has no value for 'PASSWORD'." },
        {
            new() { Files = [ThisAssembly], SecretEnvironment = { ["COMPOSE_FILE"] = "" } },
            "SecretEnvironment has the key 'COMPOSE_FILE', which Compose ignores here. Use ComposeOptions.Files."
        },
        {
            new() { Files = [ThisAssembly], Environment = { ["TAG"] = "1" }, SecretEnvironment = { ["TAG"] = "2" } },
            "SecretEnvironment has the key 'TAG', which Environment has too."
        },
    };

    private const string MalformedName =
        "is malformed: a name consists of lowercase Latin letters, digits, '_' and '-', and begins with a letter or a digit.";

    private static string ThisAssembly => typeof(StartComposeProjectTests).Assembly.Location;

    [Theory]
    [MemberData(nameof(Impossible))]
    public async Task StartComposeProjectAsync_OptionThatCannotWork_ThrowsAndStartsNothing(ComposeOptions options, string problem)
    {
        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => _engine.StartComposeProjectAsync(options));

        // Assert
        Assert.StartsWith($"ComposeOptions.{problem}", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_handler.Requests);
        Assert.Empty(_docker.Calls);
    }

    [Fact(Skip = "Elsewhere these are two variables.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task StartComposeProjectAsync_SecretWithTheNameOfAVariableInAnotherCase_Throws()
    {
        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => _engine.StartComposeProjectAsync(
            Options with { Environment = new Dictionary<string, string> { ["TAG"] = "1" }, SecretEnvironment = new Dictionary<string, string> { ["Tag"] = "2" } }));

        // Assert
        Assert.StartsWith("ComposeOptions.SecretEnvironment has the key 'Tag', which Environment has too.", exception.Message, StringComparison.Ordinal);
    }

    // The library looks twice a second.
    private void AnswerNothingFor(TimeSpan time)
    {
        for (var i = 0; i < time.TotalSeconds * 2; i++)
            _handler.AnswerProject();
    }

    private static ComposeOptions WithName(string name) => new() { Files = [ThisAssembly], ProjectName = name };

    private static ComposeOptions WithVariable(string name, string? value = "") => new() { Files = [ThisAssembly], Environment = { [name] = value! } };

    private string InDirectory(string name) => Path.Combine(_docker.DirectoryPath, name);
}
