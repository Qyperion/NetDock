using NetDock.Networks;
using NetDock.Tests.Fakes;

using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.Tests.Networks;

public sealed class DockerNetworkTests
{
    private const string NameTaken = """{"message":"network with name tests already exists"}""";
    private const string InUse = """{"message":"error while removing network: network tests has active endpoints (name:\"db\")"}""";

    private readonly FakeEngineHandler _handler = new();
    private readonly List<string> _log = [];
    private readonly List<DockerException> _cleanupFailures = [];
    private readonly DockerEngine _engine;

    public DockerNetworkTests() =>
        _engine = _handler.CreateEngine(new DockerEngineOptions { Log = _log.Add, CleanupFailed = _cleanupFailures.Add });

    [Fact]
    public async Task CreateNetworkAsync_FreeName_CreatesANetworkThatDisposingRemoves()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Created, """{"Id":"n1","Warning":""}""");
        _handler.Answer(HttpMethod.Delete, "networks/n1", HttpStatusCode.NoContent);

        // Act
        var network = await _engine.CreateNetworkAsync("tests");
        await network.DisposeAsync();

        // Assert
        Assert.Equal("n1", network.Id);
        Assert.Equal("tests", network.Name);
        Assert.Equal(["POST networks/create", "DELETE networks/n1"], Sent());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"Name":"tests","CheckDuplicate":true}"""), JsonNode.Parse(_handler.Requests[0].Body!)));
    }

    [Fact]
    public async Task CreateNetworkAsync_TakenName_Throws()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.CreateNetworkAsync("tests"));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("Docker failed to create network 'tests': network with name tests already exists", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task CreateNetworkAsync_EmptyName_ThrowsAndSendsNothing(string name)
    {
        // Act
        await Assert.ThrowsAsync<ArgumentException>("name", () => _engine.CreateNetworkAsync(name));
        await Assert.ThrowsAsync<ArgumentException>("name", () => _engine.GetOrCreateNetworkAsync(name));

        // Assert
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_ExistingNetwork_IsReturnedAndDisposingKeepsIt()
    {
        // Arrange
        AnswerList("""[{"Id":"n0","Name":"tests-2"},{"Id":"n1","Name":"tests"}]""");

        // Act
        var network = await _engine.GetOrCreateNetworkAsync("tests");
        await network.DisposeAsync();

        // Assert
        Assert.Equal("n1", network.Id);
        Assert.Equal("tests", network.Name);
        Assert.Equal(["GET networks"], Sent());
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_NoNetworkWithExactlyThisName_CreatesIt()
    {
        // Arrange
        AnswerList("""[{"Id":"ad41","Name":"foreign"},{"Id":"n2","Name":"ad-2"},{"Id":"n3","Name":"AD"}]""");
        AnswerCreate(HttpStatusCode.Created, """{"Id":"n1"}""");
        _handler.Answer(HttpMethod.Delete, "networks/n1", HttpStatusCode.NoContent);

        // Act
        var network = await _engine.GetOrCreateNetworkAsync("ad");
        await network.DisposeAsync();

        // Assert
        Assert.Equal("n1", network.Id);
        Assert.Equal(["GET networks", "POST networks/create", "DELETE networks/n1"], Sent());
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_SomebodyElseCreatesItFirst_ReturnsThatOne()
    {
        // Arrange
        AnswerList("[]");
        AnswerList("""[{"Id":"n1","Name":"tests"}]""");
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);

        // Act
        var network = await _engine.GetOrCreateNetworkAsync("tests");
        await network.DisposeAsync();

        // Assert
        Assert.Equal("n1", network.Id);
        Assert.Equal(["GET networks", "POST networks/create", "GET networks"], Sent());
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_SomebodyElseCreatesAndRemovesIt_CreatesIt()
    {
        // Arrange
        AnswerList("[]");
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);
        AnswerCreate(HttpStatusCode.Created, """{"Id":"n1"}""");

        // Act
        var network = await _engine.GetOrCreateNetworkAsync("tests");

        // Assert
        Assert.Equal("n1", network.Id);
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_NameTakenByANetworkThatIsNotListed_GivesUp()
    {
        // Arrange
        AnswerList("[]");
        AnswerCreate(HttpStatusCode.Conflict, NameTaken);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.GetOrCreateNetworkAsync("tests"));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_CallsAtTheSameTime_CreateOneNetworkOnAnEngineThatAllowsSeveral()
    {
        // Arrange
        var created = 0;
        _handler
            .Answer(HttpMethod.Get, "networks", (_, _) => Task.FromResult(FakeEngineHandler.CreateResponse(
                HttpStatusCode.OK,
                $"[{string.Join(',', Enumerable.Range(1, created).Select(i => $$"""{"Id":"n{{i}}","Name":"tests"}"""))}]")))
            .Answer(HttpMethod.Post, "networks/create", async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), token);
                return FakeEngineHandler.CreateResponse(HttpStatusCode.Created, $$"""{"Id":"n{{Interlocked.Increment(ref created)}}"}""");
            });

        // Act
        var networks = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _engine.GetOrCreateNetworkAsync("tests")));

        // Assert
        Assert.All(networks, n => Assert.Equal("n1", n.Id));
        Assert.Equal(1, created);
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_CancelledWhileAnotherCallRuns_ThrowsAndLetsNobodyElseIn()
    {
        // Arrange
        var created = 0;
        var mayAnswer = new TaskCompletionSource();
        _handler
            .Answer(HttpMethod.Get, "networks", async (_, _) =>
            {
                var networks = created == 0 ? "[]" : """[{"Id":"n1","Name":"tests"}]""";
                await mayAnswer.Task;
                return FakeEngineHandler.CreateResponse(HttpStatusCode.OK, networks);
            })
            .Answer(HttpMethod.Post, "networks/create", (_, _) => Task.FromResult(
                FakeEngineHandler.CreateResponse(HttpStatusCode.Created, $$"""{"Id":"n{{Interlocked.Increment(ref created)}}"}""")));
        using var cancellation = new CancellationTokenSource();
        var running = _engine.GetOrCreateNetworkAsync("tests");
        var cancelled = _engine.GetOrCreateNetworkAsync("tests", cancellation.Token);
        var waiting = _engine.GetOrCreateNetworkAsync("tests");

        // Act
        cancellation.Cancel();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        mayAnswer.SetResult();
        Assert.Equal(["n1", "n1"], (await Task.WhenAll(running, waiting)).Select(n => n.Id));
        Assert.Equal(["GET networks", "POST networks/create", "GET networks"], Sent());
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task RemoveAsync_RemovedOrGone_Succeeds(HttpStatusCode status)
    {
        // Arrange
        var network = await FindAsync();
        _handler.Answer(HttpMethod.Delete, "networks/n1", status);

        // Act
        await network.RemoveAsync();

        // Assert
        Assert.Equal("DELETE networks/n1", _handler.Requests[^1].ToString());
    }

    [Fact]
    public async Task RemoveAsync_NetworkInUse_Throws()
    {
        // Arrange
        var network = await FindAsync();
        _handler.Answer(HttpMethod.Delete, "networks/n1", HttpStatusCode.Forbidden, InUse);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => network.RemoveAsync());

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.StartsWith("Docker failed to remove network 'tests': error while removing network", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisposeAsync_SecondTimeAfterTheEngine_ReportsNothing()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Created, """{"Id":"n1"}""");
        _handler.Answer(HttpMethod.Delete, "networks/n1", HttpStatusCode.NoContent);
        var network = await _engine.CreateNetworkAsync("tests");
        await network.DisposeAsync();
        await _engine.DisposeAsync();

        // Act
        await network.DisposeAsync();

        // Assert
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_AnotherCallRemovesItAndThenTheEngineIsDisposed_ReportsNothing()
    {
        // Arrange: the engine has not answered the first call yet.
        AnswerCreate(HttpStatusCode.Created, """{"Id":"n1"}""");
        _handler
            .Answer(HttpMethod.Delete, "networks/n1", (_, cancellationToken) => FakeContainer.StaySilentAsync(cancellationToken))
            .Answer(HttpMethod.Delete, "networks/n1", HttpStatusCode.NoContent);
        var network = await _engine.CreateNetworkAsync("tests");
        var first = network.DisposeAsync().AsTask();

        // Act
        await network.DisposeAsync();
        await _engine.DisposeAsync();
        await first.WaitAsync(Eventually.Limit);

        // Assert
        Assert.Empty(_cleanupFailures);
    }

    [Fact]
    public async Task DisposeAsync_NetworkInUse_ReportsInsteadOfThrowing()
    {
        // Arrange
        AnswerCreate(HttpStatusCode.Created, """{"Id":"n1"}""");
        _handler.Answer(HttpMethod.Delete, "networks/n1", HttpStatusCode.Forbidden, InUse);
        var network = await _engine.CreateNetworkAsync("tests");

        // Act
        await network.DisposeAsync();

        // Assert
        var failure = Assert.Single(_cleanupFailures);
        Assert.Equal(HttpStatusCode.Forbidden, failure.StatusCode);
        Assert.Equal(
            "Docker failed to remove network 'tests': error while removing network: network tests has active endpoints (name:\"db\")",
            failure.Message);
        Assert.Contains(failure.Message, _log);
    }

    private async Task<DockerNetwork> FindAsync()
    {
        AnswerList("""[{"Id":"n1","Name":"tests"}]""");
        return await _engine.GetOrCreateNetworkAsync("tests");
    }

    private void AnswerCreate(HttpStatusCode status, string json) => _handler.Answer(HttpMethod.Post, "networks/create", status, json);

    private void AnswerList(string json) => _handler.Answer(HttpMethod.Get, "networks", HttpStatusCode.OK, json);

    private string[] Sent() => [.. _handler.Requests.Select(r => r.ToString())];
}
