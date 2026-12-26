using NetDock.Images;
using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Images;

public sealed class DockerImageTests
{
    private const string InUse = """{"message":"conflict: unable to delete 1a2b (cannot be forced) - image is being used by running container 3c4d"}""";

    private readonly FakeEngineHandler _handler = new();
    private readonly List<DockerException> _cleanupFailures = [];
    private readonly DockerEngine _engine;
    private readonly DockerImage _image;

    public DockerImageTests()
    {
        _engine = _handler.CreateEngine(new DockerEngineOptions { CleanupFailed = _cleanupFailures.Add });
        _image = new DockerImage(_engine, "sha256:1a2b", "orders-api:test");
    }

    // The tag leads to this build, to another one or nowhere. Under another name the image belongs to somebody else, too.
    [Theory]
    [InlineData("""{"Id":"sha256:1a2b"}""", null, "images/orders-api:test")]
    [InlineData("""{"Id":"sha256:5e6f"}""", """{"Id":"sha256:1a2b","RepoTags":[]}""", "images/sha256:1a2b")]
    [InlineData("""{"Id":"sha256:5e6f"}""", """{"Id":"sha256:1a2b","RepoTags":["other:test"]}""", null)]
    [InlineData(null, null, "images/sha256:1a2b")]
    public async Task DisposeAsync_TagOfThisOrAnotherBuild_RemovesOnlyWhatIsOfThisOne(string? tagged, string? image, string? removed)
    {
        // Arrange
        Answer("orders-api:test", tagged);
        Answer("sha256:1a2b", image);
        if (removed is not null)
            _handler.Answer(HttpMethod.Delete, removed, tagged is null ? HttpStatusCode.NotFound : HttpStatusCode.OK, "[]");

        // Act
        await _image.DisposeAsync();

        // Assert
        Assert.Equal(removed is null ? [] : [removed], _handler.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path));
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_SecondTimeAfterTheEngine_ReportsNothing()
    {
        // Arrange
        Answer("orders-api:test", """{"Id":"sha256:1a2b"}""");
        _handler.Answer(HttpMethod.Delete, "images/orders-api:test", HttpStatusCode.OK, "[]");
        await _image.DisposeAsync();
        await _engine.DisposeAsync();

        // Act
        await _image.DisposeAsync();

        // Assert
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_AnotherCallRemovesItAndThenTheEngineIsDisposed_ReportsNothing()
    {
        // Arrange: the engine has not answered the first call yet.
        _handler
            .Answer(HttpMethod.Get, "images/orders-api:test/json", (_, cancellationToken) => FakeContainer.StaySilentAsync(cancellationToken))
            .Answer(HttpMethod.Get, "images/orders-api:test/json", HttpStatusCode.OK, """{"Id":"sha256:1a2b"}""")
            .Answer(HttpMethod.Delete, "images/orders-api:test", HttpStatusCode.OK, "[]");
        var first = _image.DisposeAsync().AsTask();

        // Act
        await _image.DisposeAsync();
        await _engine.DisposeAsync();
        await first.WaitAsync(Eventually.Limit);

        // Assert
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_ContainerUsesTheImage_ReportsTheFailure()
    {
        // Arrange
        _handler.Answer(HttpMethod.Get, "images/orders-api:test/json", HttpStatusCode.OK, """{"Id":"sha256:1a2b"}""")
            .Answer(HttpMethod.Delete, "images/orders-api:test", HttpStatusCode.Conflict, InUse);

        // Act
        await _image.DisposeAsync();
        var exception = await Assert.ThrowsAsync<DockerException>(() => _image.RemoveAsync());

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, Assert.Single(_cleanupFailures).StatusCode);
        Assert.StartsWith("Docker failed to remove image 'orders-api:test': conflict", exception.Message, StringComparison.Ordinal);
    }

    private void Answer(string name, string? image) => _handler.Answer(
        HttpMethod.Get, $"images/{name}/json", image is null ? HttpStatusCode.NotFound : HttpStatusCode.OK, image ?? """{"message":"No such image"}""");
}
