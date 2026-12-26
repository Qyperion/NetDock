using NetDock.Containers;
using NetDock.Images;
using NetDock.Tests.Fakes;

using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.Tests.Containers;

public sealed class ContainerCreationTests
{
    private const string Create = "POST containers/create?name=db";
    private const string Remove = "DELETE containers/c0?force=true&v=true";
    private const string WaitForRemoval = "POST containers/c0/wait?condition=removed";
    private const string NoImage = """{"message":"No such image: redis:alpine"}""";
    private const string NameTaken = """{"message":"Conflict. The container name \"/db\" is already in use by container \"c0\"."}""";

    private readonly FakeEngineHandler _handler = new();
    private readonly List<string> _log = [];

    [Fact]
    public async Task CreateContainerAsync_GivenName_IsTheNameOfTheResult()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Created);

        // Act
        var container = await CreateAsync();

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal("db", container.Name);
        Assert.Equal([Create], Sent());
    }

    [Fact]
    public async Task CreateContainerAsync_NameChosenByDocker_IsTheNameOfTheResult()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Created);
        _handler.Answer(HttpMethod.Get, "containers/c1/json", HttpStatusCode.OK, FakeEngineHandler.Inspection().Replace("/db", "/brave_tesla"));

        // Act
        var container = await CreateAsync(name: null);

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal("brave_tesla", container.Name);
        Assert.Equal(["POST containers/create", "GET containers/c1/json"], Sent());
    }

    [Theory]
    [InlineData("db", "container 'db'")]
    [InlineData(null, "container 'brave_tesla' of image 'redis:alpine'")]
    public async Task StartAsync_NameChosenByDocker_StandsBesideTheImageInMessages(string? name, string expected)
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Created);
        _handler
            .Answer(HttpMethod.Get, "containers/c1/json", HttpStatusCode.OK, FakeEngineHandler.Inspection().Replace("/db", "/brave_tesla"))
            .Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.InternalServerError, """{"message":"no space left on device"}""");
        var container = await CreateAsync(name: name);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.StartAsync());

        // Assert
        Assert.Equal($"Docker failed to start {expected}: no space left on device", exception.Message);
    }

    [Fact]
    public async Task CreateContainerAsync_ChosenNameCannotBeRead_RemovesTheContainer()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Created);
        using var cancellation = new CancellationTokenSource();
        _handler
            .Answer(HttpMethod.Get, "containers/c1/json", async (_, token) =>
            {
                await cancellation.CancelAsync();
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException();
            })
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.NoContent);

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateAsync(name: null, cancellationToken: cancellation.Token));

        // Assert
        Assert.Equal(["POST containers/create", "GET containers/c1/json", "DELETE containers/c1?force=true&v=true"], Sent());
    }

    [Fact]
    public async Task CreateContainerAsync_EngineRefuses_ThrowsWithTheNameAndTheReason()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.BadRequest, """{"message":"bind source path does not exist: /srv"}""");

        // Act
        var named = await Assert.ThrowsAsync<DockerException>(() => CreateAsync());
        var unnamed = await Assert.ThrowsAsync<DockerException>(() => CreateAsync(name: null));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, named.StatusCode);
        Assert.Equal("Docker failed to create container 'db': bind source path does not exist: /srv", named.Message);
        Assert.Equal("Docker failed to create a container of image 'redis:alpine': bind source path does not exist: /srv", unnamed.Message);
    }

    [Fact]
    public async Task CreateContainerAsync_EngineWarns_WritesTheWarningToTheLog()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Created, """{"Id":"c1","Warnings":["Published ports are discarded when using host network mode"]}""");

        // Act
        await CreateAsync();

        // Assert
        Assert.Contains("Docker warns about container 'db': Published ports are discarded when using host network mode", _log);
    }

    [Fact]
    public async Task CreateContainerAsync_TakenName_ThrowsAndRemovesNothing()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateAsync());

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal(
            "Docker failed to create container 'db': Conflict. The container name \"/db\" is already in use by container \"c0\".",
            exception.Message);
        Assert.Equal([Create], Sent());
    }

    [Fact]
    public async Task CreateContainerAsync_ReplaceExisting_RemovesTheContainerWithTheNameAndCreatesAgain()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);
        AnswerCreate(HttpStatusCode.Created);
        AnswerList("""[{"Id":"c2","Names":["/my-db"]},{"Id":"c0","Names":["/web/db","/db"]},{"Id":"c3","Names":["/db2"]}]""");
        _handler.Answer(HttpMethod.Delete, "containers/c0", HttpStatusCode.NoContent);

        // Act
        var container = await CreateAsync(replaceExisting: true);

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal([Create, "list", Remove, Create], Sent());
        Assert.Equal("""?all=true&filters={"name":["db"]}""", Uri.UnescapeDataString(_handler.Requests[1].Query));
        Assert.Equal(_handler.Requests[0].Body, _handler.Requests[^1].Body);
    }

    [Fact]
    public async Task CreateContainerAsync_SomebodyElseIsRemovingTheContainer_WaitsUntilTheNameIsFree()
    {
        // Arrange
        var isGone = false;
        _handler
            .Answer(HttpMethod.Post, "containers/create", (_, _) => Task.FromResult(isGone
                ? FakeEngineHandler.CreateResponse(HttpStatusCode.Created, """{"Id":"c1"}""")
                : FakeEngineHandler.CreateResponse(HttpStatusCode.Conflict, NameTaken)))
            .Answer(HttpMethod.Delete, "containers/c0", (_, _) => Task.FromResult(
                FakeEngineHandler.CreateResponse(isGone ? HttpStatusCode.NotFound : HttpStatusCode.Conflict, """{"message":"removal is already in progress"}""")))
            .Answer(HttpMethod.Post, "containers/c0/wait", async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), token);
                isGone = true;
                return FakeEngineHandler.CreateResponse(HttpStatusCode.OK, """{"StatusCode":137}""");
            });
        AnswerList("""[{"Id":"c0","Names":["/db"]}]""");

        // Act
        var container = await CreateAsync(replaceExisting: true);

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal([Create, "list", Remove, WaitForRemoval, Create], Sent());
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"Id":"db0","Names":["/web"]},{"Id":"c2","Names":["/web/db"]},{"Id":"c3","Names":[]}]""")]
    public async Task CreateContainerAsync_NameIsFreeAgain_RemovesNothing(string containers)
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);
        AnswerCreate(HttpStatusCode.Created);
        AnswerList(containers);

        // Act
        await CreateAsync(replaceExisting: true);

        // Assert
        Assert.Equal([Create, "list", Create], Sent());
    }

    [Fact]
    public async Task CreateContainerAsync_NameIsTakenAgain_ThrowsAfterTheSecondAttempt()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);
        AnswerList("""[{"Id":"c0","Names":["/db"]}]""");
        _handler.Answer(HttpMethod.Delete, "containers/c0", HttpStatusCode.NoContent);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateAsync(replaceExisting: true));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal([Create, "list", Remove, Create], Sent());
    }

    [Fact]
    public async Task CreateContainerAsync_ExistingContainerCannotBeRemoved_Throws()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);
        AnswerList("""[{"Id":"c0","Names":["/db"]}]""");
        _handler.Answer(HttpMethod.Delete, "containers/c0", HttpStatusCode.InternalServerError, """{"message":"The device is busy"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateAsync(replaceExisting: true));

        // Assert
        Assert.Equal("Docker failed to remove container 'db': The device is busy", exception.Message);
        Assert.Equal([Create, "list", Remove], Sent());
    }

    [Fact]
    public async Task CreateContainerAsync_MissingImage_IsPulledBeforeTheSecondAttempt()
    {
        // Arrange
        var requestsBeforePull = 0;
        var configured = 0;
        var puller = new FakeImagePuller(() => requestsBeforePull = _handler.Requests.Count);
        AnswerCreate(HttpStatusCode.NotFound, NoImage);
        AnswerCreate(HttpStatusCode.Created);

        // Act
        var container = await CreateAsync(puller: puller, configureRequest: _ => configured++);

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal(["redis:alpine"], puller.Images);
        Assert.Equal(1, requestsBeforePull);
        Assert.Equal(1, configured);
        Assert.Equal([Create, Create], Sent());
        Assert.Equal(_handler.Requests[0].Body, _handler.Requests[1].Body);
    }

    [Fact]
    public async Task CreateContainerAsync_ImageMissingAfterThePull_ThrowsWithoutAnotherPull()
    {
        // Arrange
        var puller = new FakeImagePuller();
        AnswerCreate(HttpStatusCode.NotFound, NoImage);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateAsync(puller: puller));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Single(puller.Images);
        Assert.Equal([Create, Create], Sent());
    }

    [Fact]
    public async Task CreateContainerAsync_MissingImageAndTakenName_PullsAndThenReplaces()
    {
        // Arrange
        var puller = new FakeImagePuller();
        AnswerCreate(HttpStatusCode.NotFound, NoImage);
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);
        AnswerCreate(HttpStatusCode.Created);
        AnswerList("""[{"Id":"c0","Names":["/db"]}]""");
        _handler.Answer(HttpMethod.Delete, "containers/c0", HttpStatusCode.NoContent);

        // Act
        var container = await CreateAsync(puller: puller, replaceExisting: true);

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Single(puller.Images);
        Assert.Equal([Create, Create, "list", Remove, Create], Sent());
    }

    [Fact]
    public async Task CreateContainerAsync_AlwaysPullFails_ThrowsItsReason()
    {
        // Arrange
        var failure = new DockerException("Docker failed to pull image 'redis:alpine': exit code 1.");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateAsync(PullPolicy.Always, new FakeImagePuller(() => throw failure)));

        // Assert
        Assert.Same(failure, exception);
        Assert.Empty(_handler.Requests);
    }

    // The engine also answers with this status when something else is missing, and then the pull tells nothing about it.
    [Theory]
    [InlineData("No such image: redis:alpine")]
    [InlineData("The plugin nfs is not found.")]
    public async Task CreateContainerAsync_PullOfAMissingImageFails_ThrowsWithBothReasons(string reason)
    {
        // Arrange
        var failure = new DockerException("Docker failed to pull image 'redis:alpine': exit code 1.\nError response from daemon: manifest unknown");
        AnswerCreate(HttpStatusCode.NotFound, $$"""{"message":"{{reason}}"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateAsync(puller: new FakeImagePuller(() => throw failure)));

        // Assert
        Assert.Equal($"Docker failed to create container 'db': {reason.TrimEnd('.')}. Then {failure.Message}", exception.Message);
        Assert.Null(exception.StatusCode);
        Assert.Same(failure, exception.InnerException);
        Assert.Equal([Create], Sent());
    }

    [Fact]
    public async Task CreateContainerAsync_CancelledDuringThePullOfAMissingImage_ThrowsOperationCanceled()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var puller = new FakeImagePuller(() =>
        {
            cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        });
        AnswerCreate(HttpStatusCode.NotFound, NoImage);

        // Act
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateAsync(puller: puller, cancellationToken: cancellation.Token));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public async Task CreateContainerAsync_AlwaysPull_PullsOnceBeforeTheFirstAttempt()
    {
        // Arrange
        var requestsBeforePull = -1;
        var puller = new FakeImagePuller(() => requestsBeforePull = _handler.Requests.Count);
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);
        AnswerCreate(HttpStatusCode.Created);
        AnswerList("""[{"Id":"c0","Names":["/db"]}]""");
        _handler.Answer(HttpMethod.Delete, "containers/c0", HttpStatusCode.NoContent);

        // Act
        await CreateAsync(PullPolicy.Always, puller, replaceExisting: true);

        // Assert
        Assert.Equal(["redis:alpine"], puller.Images);
        Assert.Equal(0, requestsBeforePull);
    }

    [Theory]
    [InlineData(PullPolicy.Never, 0)]
    [InlineData(PullPolicy.Always, 1)]
    public async Task CreateContainerAsync_MissingImageWithAnotherPolicy_ThrowsAtOnce(PullPolicy policy, int pulls)
    {
        // Arrange
        var puller = new FakeImagePuller();
        AnswerCreate(HttpStatusCode.NotFound, NoImage);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateAsync(policy, puller));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Docker failed to create container 'db': No such image: redis:alpine", exception.Message);
        Assert.Equal(pulls, puller.Images.Count);
        Assert.Equal([Create], Sent());
    }

    // No registry knows an image by its id, and the answer of the public one would only hide the reason.
    [Fact]
    public async Task CreateContainerAsync_MissingImageGivenByItsId_IsNotPulled()
    {
        // Arrange
        var puller = new FakeImagePuller();
        AnswerCreate(HttpStatusCode.NotFound, """{"message":"No such image: sha256:5d48"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _handler.CreateEngine(pullAsync: puller.PullAsync).CreateContainerAsync(new ContainerOptions { Image = "sha256:5d48", Name = "db" }));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Docker failed to create container 'db': No such image: sha256:5d48", exception.Message);
        Assert.Empty(puller.Images);
    }

    [Fact]
    public async Task CreateContainerAsync_MissingImageWithADigest_IsPulled()
    {
        // Arrange
        var puller = new FakeImagePuller();
        AnswerCreate(HttpStatusCode.NotFound, """{"message":"No such image: redis@sha256:5d48"}""");
        AnswerCreate(HttpStatusCode.Created);

        // Act
        await _handler.CreateEngine(pullAsync: puller.PullAsync).CreateContainerAsync(new ContainerOptions { Image = "redis@sha256:5d48", Name = "db" });

        // Assert
        Assert.Equal(["redis@sha256:5d48"], puller.Images);
    }

    private Task<DockerContainer> CreateAsync(
        PullPolicy policy = PullPolicy.Missing,
        FakeImagePuller? puller = null,
        string? name = "db",
        bool replaceExisting = false,
        Action<JsonObject>? configureRequest = null,
        CancellationToken cancellationToken = default)
    {
        var engine = _handler.CreateEngine(new DockerEngineOptions { Log = _log.Add }, (puller ?? new FakeImagePuller()).PullAsync);
        return engine.CreateContainerAsync(
            new ContainerOptions
            {
                Image = "redis:alpine",
                Name = name,
                PullPolicy = policy,
                ReplaceExisting = replaceExisting,
                ConfigureRequest = configureRequest,
            },
            cancellationToken);
    }

    private void AnswerCreate(HttpStatusCode status, string json = """{"Id":"c1","Warnings":[]}""") =>
        _handler.Answer(HttpMethod.Post, "containers/create", status, json);

    private void AnswerList(string containers) => _handler.Answer(
        HttpMethod.Get,
        "containers/json",
        HttpStatusCode.OK,
        containers.Replace("\"Names\"", "\"Image\":\"redis:alpine\",\"State\":\"running\",\"Names\"", StringComparison.Ordinal));

    private string[] Sent() => [.. _handler.Requests.Select(r => r.Path == "containers/json" ? "list" : r.ToString())];
}
