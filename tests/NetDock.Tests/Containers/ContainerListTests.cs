using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.Tests.Containers;

public sealed class ContainerListTests
{
    private readonly FakeEngineHandler _handler = new();
    private readonly DockerEngine _engine;

    public ContainerListTests() => _engine = _handler.CreateEngine();

    public static TheoryData<ContainerFilter> EmptyFilters => new(
        new ContainerFilter(),
        new ContainerFilter { Network = null, Labels = new Dictionary<string, string>() });

    [Fact]
    public async Task ListContainersAsync_Answer_IsReadWithoutTheDetailsOfTheEngine()
    {
        // Arrange
        AnswerList("""
            [
                {"Id":"c1","Names":["/web/sql","/db"],"Image":"redis:alpine","State":"running","Status":"Up 5 minutes"},
                {"Id":"c2","Names":["/web"],"Image":"sha256:69447917","State":"created","Status":"Created","NetworkSettings":{"Networks":{"bridge":{"NetworkID":""}}}},
                {"Id":"c3","Names":[],"Image":"alpine","State":"dead","Status":"Dead"}
            ]
            """);

        // Act
        var containers = await _engine.ListContainersAsync();

        // Assert
        Assert.Equal(
            [
                new ContainerSummary("c1", "db", "redis:alpine", ContainerStatus.Running),
                new ContainerSummary("c2", "web", "sha256:69447917", ContainerStatus.Created),
                new ContainerSummary("c3", "c3", "alpine", ContainerStatus.Dead),
            ],
            containers);
    }

    [Theory]
    [MemberData(nameof(EmptyFilters))]
    public async Task ListContainersAsync_EmptyFilter_AsksForAllContainers(ContainerFilter filter)
    {
        // Arrange
        AnswerList("""[{"Id":"c1","Names":["/db"],"Image":"alpine","State":"exited"}]""");

        // Act
        var containers = await _engine.ListContainersAsync(filter);

        // Assert
        Assert.Single(containers);
        Assert.Equal("?all=true&filters={}", Uri.UnescapeDataString(Assert.Single(_handler.Requests).Query));
    }

    [Fact]
    public async Task ListContainersAsync_Filter_IsSentAsEscapedJson()
    {
        // Arrange
        AnswerList("[]");
        var filter = new ContainerFilter { Network = "tests & more", Labels = { ["run"] = "1a", ["purpose"] = "база \"даних\" #1 = 100%", ["empty"] = "" } };

        // Act
        await _engine.ListContainersAsync(filter);

        // Assert
        var query = Assert.Single(_handler.Requests).Query;
        const string start = "?all=true&filters=";
        Assert.StartsWith(start, query, StringComparison.Ordinal);
        Assert.Matches("^[A-Za-z0-9%._~-]+$", query[start.Length..]);
        var filters = JsonNode.Parse(Uri.UnescapeDataString(query[start.Length..]))!;
        Assert.Equal(["network", "label"], filters.AsObject().Select(f => f.Key));
        Assert.Equal(["tests & more"], filters["network"]!.AsArray().Select(v => (string?)v));
        Assert.Equal(["run=1a", "purpose=база \"даних\" #1 = 100%", "empty="], filters["label"]!.AsArray().Select(v => (string?)v));
    }

    [Fact]
    public async Task ListContainersAsync_NetworkWhoseIdBeginsWithTheName_IsLeftOut()
    {
        // Arrange
        AnswerList("""
            [
                {"Id":"c1","Names":["/db"],"Image":"alpine","State":"running","NetworkSettings":{"Networks":{"ad":{"NetworkID":"0f3c"},"other":{"NetworkID":"1b"}}}},
                {"Id":"c2","Names":["/foreign"],"Image":"alpine","State":"running","NetworkSettings":{"Networks":{"foreign":{"NetworkID":"ad41"}}}},
                {"Id":"c3","Names":["/isolated"],"Image":"alpine","State":"running","NetworkSettings":{"Networks":{}}},
                {"Id":"c4","Names":["/unknown"],"Image":"alpine","State":"running"}
            ]
            """);

        // Act
        var containers = await _engine.ListContainersAsync(new ContainerFilter { Network = "ad" });

        // Assert
        Assert.Equal("c1", Assert.Single(containers).Id);
    }

    [Theory]
    [MemberData(nameof(EmptyFilters))]
    public async Task RemoveContainersAsync_EmptyFilter_ThrowsAndSendsNothing(ContainerFilter filter)
    {
        // Act
        await Assert.ThrowsAsync<ArgumentException>("filter", () => _engine.RemoveContainersAsync(filter));

        // Assert
        Assert.Empty(_handler.Requests);
    }

    // For example from a variable that is not set. Left out, it would remove the containers of all networks.
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task RemoveContainersAsync_EmptyNetwork_ThrowsAndSendsNothing(string network)
    {
        // Arrange
        var filter = new ContainerFilter { Network = network, Labels = { ["run"] = "1a" } };

        // Act
        var list = await Assert.ThrowsAsync<ArgumentException>("filter", () => _engine.ListContainersAsync(filter));
        var remove = await Assert.ThrowsAsync<ArgumentException>("filter", () => _engine.RemoveContainersAsync(filter));

        // Assert
        Assert.StartsWith("ContainerFilter.Network is empty.", list.Message, StringComparison.Ordinal);
        Assert.StartsWith("ContainerFilter.Network is empty.", remove.Message, StringComparison.Ordinal);
        Assert.Empty(_handler.Requests);
    }

    // Docker would end the key 'team=blue' at the '=' and find the containers of another label.
    [Theory]
    [InlineData("", "ContainerFilter.Labels has an empty key.")]
    [InlineData("team=blue", "ContainerFilter.Labels has a key with '=' in it, which begins with 'team'.")]
    public async Task RemoveContainersAsync_KeyThatNoLabelCanHave_ThrowsAndSendsNothing(string key, string message)
    {
        // Arrange
        var filter = new ContainerFilter { Network = "tests", Labels = { [key] = "1a" } };

        // Act
        var list = await Assert.ThrowsAsync<ArgumentException>("filter", () => _engine.ListContainersAsync(filter));
        var remove = await Assert.ThrowsAsync<ArgumentException>("filter", () => _engine.RemoveContainersAsync(filter));

        // Assert
        Assert.StartsWith(message, list.Message, StringComparison.Ordinal);
        Assert.StartsWith(message, remove.Message, StringComparison.Ordinal);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task RemoveContainersAsync_NetworkWhoseIdBeginsWithTheName_KeepsItsContainers()
    {
        // Arrange
        AnswerList("""
            [
                {"Id":"c1","Names":["/db"],"Image":"alpine","State":"running","NetworkSettings":{"Networks":{"ad":{"NetworkID":"0f3c"}}}},
                {"Id":"c2","Names":["/foreign"],"Image":"alpine","State":"running","NetworkSettings":{"Networks":{"foreign":{"NetworkID":"ad41"}}}}
            ]
            """);
        _handler
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.NoContent)
            .Answer(HttpMethod.Delete, "containers/c2", HttpStatusCode.NoContent);

        // Act
        var removed = await _engine.RemoveContainersAsync(new ContainerFilter { Network = "ad" });

        // Assert
        Assert.Equal(1, removed);
        Assert.Equal("containers/c1", Assert.Single(_handler.Requests, r => r.Method == HttpMethod.Delete).Path);
    }

    [Fact]
    public async Task RemoveContainersAsync_SomeAreGoneOrBeingRemoved_CountsOnlyItsOwn()
    {
        // Arrange
        AnswerList(4);
        _handler
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.NoContent)
            .Answer(HttpMethod.Delete, "containers/c2", HttpStatusCode.NotFound)
            .Answer(HttpMethod.Delete, "containers/c3", HttpStatusCode.Conflict)
            .Answer(HttpMethod.Post, "containers/c3/wait", HttpStatusCode.OK, """{"StatusCode":137}""")
            .Answer(HttpMethod.Delete, "containers/c4", HttpStatusCode.NoContent);

        // Act
        var removed = await _engine.RemoveContainersAsync(ByLabel);

        // Assert
        Assert.Equal(2, removed);
        Assert.Contains("DELETE containers/c1?force=true&v=true", _handler.Requests.Select(r => r.ToString()));
    }

    [Fact]
    public async Task RemoveContainersAsync_SeveralContainers_AreRemovedAtTheSameTime()
    {
        // Arrange
        AnswerList(3);
        var waiting = 0;
        var all = new TaskCompletionSource();
        foreach (var id in new[] { "c1", "c2", "c3" })
        {
            _handler.Answer(HttpMethod.Delete, $"containers/{id}", async (_, _) =>
            {
                if (Interlocked.Increment(ref waiting) == 3)
                    all.SetResult();

                await all.Task;
                return FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent);
            });
        }

        // Act
        var removed = await _engine.RemoveContainersAsync(ByLabel).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(3, removed);
    }

    [Fact]
    public async Task RemoveContainersAsync_OneCannotBeRemoved_RemovesTheOthersAndThrows()
    {
        // Arrange
        AnswerList(2);
        var isOtherRemoved = false;
        _handler
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.InternalServerError, """{"message":"The device is busy"}""")
            .Answer(HttpMethod.Delete, "containers/c2", async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), token);
                isOtherRemoved = true;
                return FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent);
            });

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.RemoveContainersAsync(ByLabel));

        // Assert
        Assert.True(isOtherRemoved);
        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Equal("Docker failed to remove container 'n1': The device is busy", exception.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway, null)]
    public async Task RemoveContainersAsync_SeveralCannotBeRemoved_NamesEveryFailure(HttpStatusCode second, HttpStatusCode? expected)
    {
        // Arrange
        AnswerList(3);
        _handler
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.InternalServerError, """{"message":"The device is busy"}""")
            .Answer(HttpMethod.Delete, "containers/c2", HttpStatusCode.NoContent)
            .Answer(HttpMethod.Delete, "containers/c3", second, """{"message":"The disk is full"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _engine.RemoveContainersAsync(ByLabel));

        // Assert
        Assert.Equal(
            "Docker failed to remove 2 of 3 containers.\n"
            + "Docker failed to remove container 'n1': The device is busy\n"
            + "Docker failed to remove container 'n3': The disk is full",
            exception.Message);
        Assert.Equal(expected, exception.StatusCode);
    }

    [Fact]
    public async Task RemoveContainersAsync_CancelledAfterAFailure_ThrowsOperationCanceled()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var hasFailed = new TaskCompletionSource();
        AnswerList(2);
        _handler
            .Answer(HttpMethod.Delete, "containers/c1", HttpStatusCode.InternalServerError, """{"message":"The device is busy"}""")
            .Answer(HttpMethod.Delete, "containers/c2", async (_, token) =>
            {
                await hasFailed.Task;
                await cancellation.CancelAsync();
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException();
            });
        await using var engine = _handler.CreateEngine(new DockerEngineOptions
        {
            Log = line =>
            {
                if (line.StartsWith("DELETE containers/c1", StringComparison.Ordinal))
                    hasFailed.SetResult();
            },
        });

        // Act
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RemoveContainersAsync(ByLabel, cancellation.Token));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    private static ContainerFilter ByLabel => new() { Labels = { ["run"] = "1a" } };

    private void AnswerList(int count) => AnswerList(
        $"[{string.Join(',', Enumerable.Range(1, count).Select(i => $$"""{"Id":"c{{i}}","Names":["/n{{i}}"],"Image":"alpine","State":"running"}"""))}]");

    private void AnswerList(string json) => _handler.Answer(HttpMethod.Get, "containers/json", HttpStatusCode.OK, json);
}
