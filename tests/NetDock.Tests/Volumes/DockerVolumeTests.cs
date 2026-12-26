using NetDock.Tests.Fakes;

using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.Tests.Volumes;

public sealed class DockerVolumeTests
{
    private const string OfSomebodyElse = """{"Name":"tests","Labels":null}""";
    private const string NotFound = """{"message":"get tests: no such volume"}""";
    private const string InUse = """{"message":"remove tests: volume is in use - [4a7c]"}""";

    private readonly FakeEngineHandler _handler = new();
    private readonly List<string> _log = [];
    private readonly List<DockerException> _cleanupFailures = [];
    private readonly DockerEngine _engine;

    // What the engine tells about the volume with the name 'tests'. Null when there is none.
    private string? _volume;
    private bool _isInUse;
    private bool _isSilent;

    public DockerVolumeTests()
    {
        _engine = _handler.CreateEngine(new DockerEngineOptions { Log = _log.Add, CleanupFailed = _cleanupFailures.Add });
        _handler
            // The engine creates nothing for a taken name and answers with the volume that has it, as if it were new.
            .Answer(HttpMethod.Post, "volumes/create", (request, _) => Answer(HttpStatusCode.Created, _volume ??= request.Body))
            .Answer(HttpMethod.Get, "volumes/tests", (_, cancellationToken) =>
                _isSilent ? FakeContainer.StaySilentAsync(cancellationToken)
                : _volume is null ? Answer(HttpStatusCode.NotFound, NotFound)
                : Answer(HttpStatusCode.OK, _volume))
            .Answer(HttpMethod.Delete, "volumes/tests", (_, _) =>
            {
                if (_volume is null)
                    return Answer(HttpStatusCode.NotFound, NotFound);

                if (_isInUse)
                    return Answer(HttpStatusCode.Conflict, InUse);

                _volume = null;
                return Answer(HttpStatusCode.NoContent);
            });
    }

    [Fact]
    public async Task CreateVolumeAsync_FreeName_CreatesAVolumeThatDisposingRemoves()
    {
        // Act
        var volume = await _engine.CreateVolumeAsync("tests");
        var created = _volume;
        await volume.DisposeAsync();

        // Assert
        Assert.Equal("tests", volume.Name);
        Assert.Equal("tests", (string?)JsonNode.Parse(created!)!["Name"]);
        Assert.Null(_volume);
        Assert.Empty(_cleanupFailures);
    }

    [Theory]
    [InlineData(OfSomebodyElse)]
    [InlineData("""{"Name":"tests","Labels":{}}""")]
    [InlineData("""{"Name":"tests","Labels":{"run":"1a"}}""")]
    public async Task CreateVolumeAsync_TakenName_ThrowsAndLeavesTheVolumeAlone(string existing)
    {
        // Arrange
        _volume = existing;

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.CreateVolumeAsync("tests"));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("Docker failed to create volume 'tests': a volume with this name already exists.", exception.Message);
        Assert.Equal("POST volumes/create", Assert.Single(_handler.Requests).ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task CreateVolumeAsync_EmptyName_ThrowsAndSendsNothing(string name)
    {
        // Act
        await Assert.ThrowsAsync<ArgumentException>("name", () => _engine.CreateVolumeAsync(name));
        await Assert.ThrowsAsync<ArgumentException>("name", () => _engine.GetOrCreateVolumeAsync(name));

        // Assert
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task GetOrCreateVolumeAsync_SecondCall_GetsTheVolumeThatOnlyTheFirstOneRemoves()
    {
        // Act
        var first = await _engine.GetOrCreateVolumeAsync("tests");
        var second = await _engine.GetOrCreateVolumeAsync("tests");

        // Assert
        Assert.Equal("tests", second.Name);
        await second.DisposeAsync();
        Assert.NotNull(_volume);
        await first.DisposeAsync();
        Assert.Null(_volume);
    }

    [Fact]
    public async Task RemoveAsync_VolumeOfSomebodyElse_RemovesItAndSucceedsWhenItIsGone()
    {
        // Arrange
        _volume = OfSomebodyElse;
        var volume = await _engine.GetOrCreateVolumeAsync("tests");

        // Act
        await volume.RemoveAsync();
        var removed = _volume;
        await volume.RemoveAsync();

        // Assert
        Assert.Null(removed);
        Assert.Equal(["POST volumes/create", "DELETE volumes/tests", "DELETE volumes/tests"], _handler.Requests.Select(r => r.ToString()));
    }

    // A volume plugin may allow names that Docker itself does not.
    [Fact]
    public async Task RemoveAsync_NameWithSpecialCharacters_IsEscaped()
    {
        // Arrange
        _handler.Answer(HttpMethod.Delete, "volumes/a%2Fb%3Fc", HttpStatusCode.NoContent);
        var volume = await _engine.GetOrCreateVolumeAsync("a/b?c");

        // Act
        await volume.RemoveAsync();

        // Assert
        Assert.Equal("DELETE volumes/a%2Fb%3Fc", _handler.Requests[^1].ToString());
    }

    [Fact]
    public async Task RemoveAsync_VolumeInUse_Throws()
    {
        // Arrange
        _isInUse = true;
        var volume = await _engine.CreateVolumeAsync("tests");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => volume.RemoveAsync());

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("Docker failed to remove volume 'tests': remove tests: volume is in use - [4a7c]", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeAsync_SecondTimeAfterTheEngine_ReportsNothing(bool isGoneBefore)
    {
        // Arrange
        var volume = await _engine.CreateVolumeAsync("tests");
        if (isGoneBefore)
            _volume = null;

        await volume.DisposeAsync();
        await _engine.DisposeAsync();

        // Act
        await volume.DisposeAsync();

        // Assert
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_AnotherCallRemovesItAndThenTheEngineIsDisposed_ReportsNothing()
    {
        // Arrange: the engine has not answered the first call yet.
        var volume = await _engine.CreateVolumeAsync("tests");
        _isSilent = true;
        var first = volume.DisposeAsync().AsTask();
        _isSilent = false;

        // Act
        await volume.DisposeAsync();
        await _engine.DisposeAsync();
        await first.WaitAsync(Eventually.Limit);

        // Assert
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_VolumeInUse_ReportsInsteadOfThrowing()
    {
        // Arrange
        _isInUse = true;
        var volume = await _engine.CreateVolumeAsync("tests");

        // Act
        await volume.DisposeAsync();

        // Assert
        var failure = Assert.Single(_cleanupFailures);
        Assert.Equal(HttpStatusCode.Conflict, failure.StatusCode);
        Assert.Contains(failure.Message, _log);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(OfSomebodyElse)]
    public async Task DisposeAsync_VolumeIsGoneAndPerhapsAnotherOneHasItsName_RemovesNothing(string? now)
    {
        // Arrange
        var volume = await _engine.CreateVolumeAsync("tests");
        _volume = now;

        // Act
        await volume.DisposeAsync();

        // Assert
        Assert.Equal(now, _volume);
        Assert.Empty(_cleanupFailures);
    }

    private static Task<HttpResponseMessage> Answer(HttpStatusCode status, string? json = null) =>
        Task.FromResult(FakeEngineHandler.CreateResponse(status, json));
}
