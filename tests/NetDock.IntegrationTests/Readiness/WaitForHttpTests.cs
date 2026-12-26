using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Readiness;

public sealed class WaitForHttpTests(EngineFixture docker)
{
    // Opens the port a moment after the start, then answers 503 to the first request and 200 to all others.
    private const string SlowServer =
        """
        sleep 0.5
        exec nc -lk -p 80 -e sh -c '
            while read -r line && [ ${#line} -gt 1 ]; do :; done
            status="503 Service Unavailable"
            [ -f /asked ] && status="200 OK"
            touch /asked
            echo "$status" >> /answers
            printf "HTTP/1.1 $status\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"'
        """;

    [Fact]
    public async Task WaitForHttpAsync_ServerThatIsNotReadyAtFirst_WaitsForItsSuccess()
    {
        // Arrange
        await using var container = await StartAsync(SlowServer);

        // Act
        await container.WaitForHttpAsync(80, "/health");

        // Assert
        Assert.Equal("503 Service Unavailable\n200 OK", await DockerCommand.RunAsync("exec", container.Id, "cat", "/answers"));
    }

    [Fact]
    public async Task WaitForHttpAsync_AnyStatusIsReady_TakesTheFirstAnswer()
    {
        // Arrange
        await using var container = await StartAsync(SlowServer);

        // Act
        await container.WaitForHttpAsync(80, isReady: _ => true);

        // Assert
        Assert.Equal("503 Service Unavailable", await DockerCommand.RunAsync("exec", container.Id, "cat", "/answers"));
    }

    [Fact]
    public async Task WaitForHttpAsync_ContainerCrashes_FailsWithItsExitCode()
    {
        // Arrange
        await using var container = await StartAsync("echo No license; sleep 1; exit 3");

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForHttpAsync(80));

        // Assert
        Assert.Equal(3, exception.ExitCode);
        Assert.EndsWith("\nEnd of its log:\nNo license", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForHttpAsync_PausedContainer_WaitsUntilItGoesOn()
    {
        // Arrange
        await using var container = await StartAsync(SlowServer);
        await DockerCommand.RunAsync("pause", container.Id);

        // Act
        var waiting = container.WaitForHttpAsync(80, isReady: _ => true);
        await DockerCommand.RunAsync("unpause", container.Id);
        await waiting;

        // Assert
        Assert.Equal("503 Service Unavailable", await DockerCommand.RunAsync("exec", container.Id, "cat", "/answers"));
    }

    [Theory]
    [InlineData("80")]
    [InlineData("127.0.0.1::80")]
    public async Task WaitForHttpAsync_NothingListens_FailsWhenTheTimeIsUpWithTheLastAttempt(string publish)
    {
        // Arrange: on a busy Docker Desktop a connection can hang, so an attempt gives up long before the wait does.
        _ = docker.Engine;
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { HttpAttemptTimeout = TimeSpan.FromMilliseconds(500) });
        await using var container = await DockerCommand.StartContainerAsync(engine, "--publish", publish, "alpine", "sleep", "600");
        var endpoint = await container.GetHostEndpointAsync(80);

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForHttpAsync(80, timeout: TimeSpan.FromSeconds(5)));

        // Assert
        Assert.Contains($"\nLast attempt: http://{endpoint}/ ", exception.Message, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Fact]
    public async Task WaitForHttpAsync_PortThatIsNotPublished_ThrowsAtOnce()
    {
        // Arrange
        await using var container = await StartAsync("exec sleep 600");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.WaitForHttpAsync(81));

        // Assert
        Assert.Contains("81/tcp", exception.Message, StringComparison.Ordinal);
    }

    private Task<DockerContainer> StartAsync(string script) =>
        DockerCommand.StartContainerAsync(docker.Engine, "--publish", "80", "alpine", "sh", "-c", script);
}
