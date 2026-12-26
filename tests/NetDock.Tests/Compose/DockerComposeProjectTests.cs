using NetDock.Compose;
using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Compose;

public sealed class DockerComposeProjectTests
{
    private readonly FakeEngineHandler _handler = new();
    private readonly List<DockerException> _cleanupFailures = [];

    // One with a name of the library, so that no volume holds it.
    private readonly DockerComposeProject _project;

    public DockerComposeProjectTests() => _project = new DockerComposeProject(
        _handler.CreateEngine(new DockerEngineOptions { CleanupFailed = _cleanupFailures.Add }), "orders", "compose.yaml");

    // The first one can be gone. The last label leaves out the containers of "docker compose run".
    [Fact]
    public async Task GetContainerAsync_ServiceWithSeveralContainers_FindsTheFirstByLabelsAndDisposingKeepsIt()
    {
        // Arrange
        _handler
            .AnswerProject(["orders-web-10", "orders-web-3", "orders-web-2"])
            .Answer(HttpMethod.Get, "containers/id-of-orders-web-2/json", HttpStatusCode.OK, FakeEngineHandler.Inspection());

        // Act
        var container = await _project.GetContainerAsync("web");
        await container.DisposeAsync();

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal(
            """
            ?all=true&filters={"label":["com.docker.compose.project=orders","com.docker.compose.service=web","com.docker.compose.oneoff=False"]}
            """,
            Uri.UnescapeDataString(_handler.Requests[0].Query));
        Assert.Equal(["GET", "GET"], _handler.Requests.Select(r => r.Method.Method));
    }

    [Fact]
    public async Task GetContainerAsync_ServiceWithoutAContainer_ThrowsAndNamesTheOthers()
    {
        // Arrange
        _handler.Answer(HttpMethod.Get, "containers/json", HttpStatusCode.OK, "[]").AnswerProject(["orders-web-1", "orders-db-1"]);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _project.GetContainerAsync("api"));

        // Assert
        Assert.Equal(
            "Compose project 'orders' of 'compose.yaml' has no container of a service 'api'. It has orders-web-1, orders-db-1.",
            exception.Message);
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
    }

    [Fact]
    public async Task RemoveAsync_Project_RemovesItsContainersAndThenTheRest()
    {
        // Arrange
        _handler
            .AnswerProject(["orders-web-1", "orders-db-1"], ["orders_default", "orders_back"], ["orders_data"], [ProjectAnswers.BuiltImage])
            .AnswerRemovals(
                "containers/id-of-orders-web-1", "containers/id-of-orders-db-1", "networks/id-of-orders_default", "networks/id-of-orders_back",
                "volumes/orders_data", "images/orders-web:latest");

        // Act
        await _project.RemoveAsync();

        // Assert
        var removals = _handler.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.ToString()).ToArray();
        Assert.Equal(
            ["DELETE containers/id-of-orders-db-1?force=true&v=true", "DELETE containers/id-of-orders-web-1?force=true&v=true"],
            removals[..2].Order());
        Assert.Equal(
            [
                "DELETE images/orders-web:latest", "DELETE networks/id-of-orders_back", "DELETE networks/id-of-orders_default",
                "DELETE volumes/orders_data",
            ],
            removals[2..].Order());
        Assert.All(
            _handler.Requests.Except(_handler.Requests.Where(r => r.Method == HttpMethod.Delete)),
            r => Assert.EndsWith("""filters={"label":["com.docker.compose.project=orders"]}""", Uri.UnescapeDataString(r.Query), StringComparison.Ordinal));
    }

    // Compose marks every image that it builds. Only one without a name in the file gets this name.
    [Theory]
    [InlineData("""{"RepoTags":["orders-web:latest"],"Labels":{"com.docker.compose.service":"web"}}""", "orders-web:latest")]
    // With COMPOSE_COMPATIBILITY.
    [InlineData("""{"RepoTags":["orders_web:latest"],"Labels":{"com.docker.compose.service":"web"}}""", "orders_web:latest")]
    // The other name is in the tags of the build section.
    [InlineData("""{"RepoTags":["shop/web:1","orders-web:latest"],"Labels":{"com.docker.compose.service":"web"}}""", "orders-web:latest")]
    [InlineData("""{"RepoTags":["shop/web:latest"],"Labels":{"com.docker.compose.service":"web"}}""", null)]
    [InlineData("""{"RepoTags":["orders-web-base:latest"],"Labels":{"com.docker.compose.service":"web"}}""", null)]
    [InlineData("""{"RepoTags":["orders-web:1"],"Labels":{"com.docker.compose.service":"web"}}""", null)]
    [InlineData("""{"RepoTags":["<none>:<none>"],"Labels":{"com.docker.compose.service":"web"}}""", null)]
    [InlineData("""{"RepoTags":null,"Labels":{"com.docker.compose.service":"web"}}""", null)]
    public async Task RemoveAsync_Images_RemovesOnlyThoseThatComposeNamed(string image, string? removed)
    {
        // Arrange
        _handler.AnswerProject(images: [image]).AnswerRemovals("images/orders-web:latest", "images/orders_web:latest");

        // Act
        await _project.RemoveAsync();

        // Assert
        Assert.Equal(removed is null ? [] : [$"images/{removed}"], _handler.Removals());
    }

    [Fact]
    public async Task RemoveAsync_EverythingIsGone_Succeeds()
    {
        // Arrange
        _handler.AnswerProject(["orders-web-1"], ["orders_default"], ["orders_data"], [ProjectAnswers.BuiltImage]);
        foreach (var path in new[] { "containers/id-of-orders-web-1", "networks/id-of-orders_default", "volumes/orders_data", "images/orders-web:latest" })
            _handler.Answer(HttpMethod.Delete, path, HttpStatusCode.NotFound);

        // Act
        await _project.RemoveAsync();

        // Assert
        Assert.Equal(4, _handler.Removals().Length);
    }

    [Fact]
    public async Task RemoveAsync_ContainerCannotBeRemoved_RemovesOnlyTheOtherContainers()
    {
        // Arrange
        _handler
            .AnswerProject(["orders-web-1", "orders-db-1"], ["orders_default"], ["orders_data"])
            .Answer(HttpMethod.Delete, "containers/id-of-orders-web-1", HttpStatusCode.InternalServerError, """{"message":"The device is busy"}""")
            .AnswerRemovals("containers/id-of-orders-db-1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _project.RemoveAsync());

        // Assert
        Assert.Equal("Docker failed to remove container 'orders-web-1': The device is busy", exception.Message);
        Assert.Equal(["containers/id-of-orders-db-1", "containers/id-of-orders-web-1"], _handler.Removals().Order());
    }

    [Fact]
    public async Task RemoveAsync_SeveralThingsAreInUse_RemovesTheOthersAndNamesEveryFailure()
    {
        // Arrange
        _handler
            .AnswerProject(networks: ["orders_default"], volumes: ["orders_data", "orders_more"], images: [ProjectAnswers.BuiltImage])
            .AnswerRemovals("volumes/orders_more", "images/orders-web:latest")
            .Answer(HttpMethod.Delete, "networks/id-of-orders_default", HttpStatusCode.Forbidden, """{"message":"network has active endpoints"}""")
            .Answer(HttpMethod.Delete, "volumes/orders_data", HttpStatusCode.Conflict, """{"message":"volume is in use"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _project.RemoveAsync());

        // Assert
        Assert.Equal(
            "Docker failed to remove 2 of 4 networks, volumes and images.\n"
            + "Docker failed to remove network 'orders_default': network has active endpoints\n"
            + "Docker failed to remove volume 'orders_data': volume is in use",
            exception.Message);
        Assert.Equal(4, _handler.Removals().Length);
    }

    // Somebody may have started another project with this name since.
    [Fact]
    public async Task RemoveAsync_SecondTime_AsksForNothing()
    {
        // Arrange
        _handler.AnswerProject(volumes: ["orders_data"]).AnswerRemovals("volumes/orders_data");
        await _project.RemoveAsync();
        var requests = _handler.Requests.Count;

        // Act
        await _project.RemoveAsync();
        await _project.DisposeAsync();

        // Assert
        Assert.Equal(requests, _handler.Requests.Count);
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_Failure_ReportsInsteadOfThrowing()
    {
        // Arrange
        _handler
            .AnswerProject(volumes: ["orders_data"])
            .Answer(HttpMethod.Delete, "volumes/orders_data", HttpStatusCode.Conflict, """{"message":"volume is in use"}""");

        // Act
        await _project.DisposeAsync();

        // Assert
        Assert.Equal("Docker failed to remove volume 'orders_data': volume is in use", Assert.Single(_cleanupFailures).Message);
    }
}
