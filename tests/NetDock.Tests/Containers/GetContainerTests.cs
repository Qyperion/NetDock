using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Containers;

public sealed class GetContainerTests
{
    private readonly FakeEngineHandler _handler = new();
    private readonly DockerEngine _engine;

    public GetContainerTests() => _engine = _handler.CreateEngine();

    [Theory]
    [InlineData("db", "GET containers/db/json")]
    [InlineData("c1", "GET containers/c1/json")]
    [InlineData("web/db?x=1#top %", "GET containers/web%2Fdb%3Fx%3D1%23top%20%25/json")]
    public async Task GetContainerAsync_ExistingContainer_HasTheFullIdAndTheNameThatTheEngineTells(string idOrName, string request)
    {
        // Arrange
        _handler.Answer(HttpMethod.Get, request["GET ".Length..], HttpStatusCode.OK, FakeEngineHandler.Inspection());

        // Act
        var container = await _engine.GetContainerAsync(idOrName);

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal("db", container.Name);
        Assert.Equal(request, Assert.Single(_handler.Requests).ToString());
    }

    [Fact]
    public async Task GetContainerAsync_ExistingContainer_StaysWhenTheResultIsDisposed()
    {
        // Arrange
        _handler
            .Answer(HttpMethod.Get, "containers/db/json", HttpStatusCode.OK, FakeEngineHandler.Inspection())
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.NoContent);
        var container = await _engine.GetContainerAsync("db");

        // Act
        await container.DisposeAsync();
        var afterDisposal = _handler.Requests.Count;
        await container.RemoveAsync();

        // Assert
        Assert.Equal(1, afterDisposal);
        Assert.Equal("DELETE containers/c1?force=true&v=true", _handler.Requests[^1].ToString());
    }

    [Fact]
    public async Task GetContainerAsync_NoSuchContainer_ThrowsNotFound()
    {
        // Arrange
        _handler.Answer(HttpMethod.Get, "containers/db/json", HttpStatusCode.NotFound, """{"message":"No such container: db"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.GetContainerAsync("db"));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Docker failed to find container 'db': No such container: db", exception.Message);
    }

    // The engine takes a name that nobody has for the beginning of an id. The container would be that of somebody else.
    [Theory]
    [InlineData("db")]
    [InlineData("db455d1094f")]
    public async Task GetContainerAsync_NameIsTheBeginningOfAnotherId_ThrowsNotFound(string name)
    {
        // Arrange
        _handler.Answer(HttpMethod.Get, $"containers/{name}/json", HttpStatusCode.OK, InspectionOfAnother());

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.GetContainerAsync(name));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal(
            $"Docker failed to find container '{name}': No such container: {name}. The id of container 'strange_gould' begins with it, but the "
            + "beginning of an id needs at least 12 characters.",
            exception.Message);
    }

    // In the words of version 29 and of version 23.
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "multiple IDs found with provided prefix: db")]
    [InlineData(HttpStatusCode.InternalServerError, "Multiple IDs found with provided prefix: db")]
    public async Task GetContainerAsync_NameIsTheBeginningOfSeveralIds_ThrowsNotFound(HttpStatusCode status, string message)
    {
        // Arrange
        _handler.Answer(HttpMethod.Get, "containers/db/json", status, $$"""{"message":"{{message}}"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.GetContainerAsync("db"));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Docker failed to find container 'db': No such container: db", exception.Message);
    }

    // As docker ps shows it.
    [Fact]
    public async Task GetContainerAsync_TwelveCharactersOfAnId_FindTheContainer()
    {
        // Arrange
        _handler.Answer(HttpMethod.Get, "containers/db455d1094fe/json", HttpStatusCode.OK, InspectionOfAnother());

        // Act
        var container = await _engine.GetContainerAsync("db455d1094fe");

        // Assert
        Assert.Equal("strange_gould", container.Name);
    }

    // As a part of the path, a dot would ask for the list of all containers.
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("/db")]
    public async Task GetContainerAsync_TextThatIsNoNameAndNoId_ThrowsAndSendsNothing(string idOrName)
    {
        // Act
        await Assert.ThrowsAsync<ArgumentException>("idOrName", () => _engine.GetContainerAsync(idOrName));

        // Assert
        Assert.Empty(_handler.Requests);
    }

    private static string InspectionOfAnother() => FakeEngineHandler.Inspection()
        .Replace("\"c1\"", $"\"db455d1094fe{new string('0', 52)}\"")
        .Replace("/db", "/strange_gould");
}
