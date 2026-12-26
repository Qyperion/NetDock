using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Readiness;

public sealed class WaitForPortTests(EngineFixture docker)
{
    [Fact]
    public async Task WaitForPortAsync_ProcessWithoutRightsListensLater_ReturnsWhenOthersCanConnect()
    {
        // Arrange
        await using var container = await StartAsync(
            docker.Engine, "sleep 0.5; exec nc -lk -s 0.0.0.0 -p 8080 -e true", "--user", "1234:5678", "--cap-drop", "ALL");

        // Act
        await container.WaitForPortAsync(8080);

        // Assert
        await ConnectAsOthersAsync(container, 8080);
    }

    // Docker Desktop accepts connections to the published port all the time. A server that is open for IPv4 and IPv6 on one socket
    // has the loopback address in this form.
    [Fact]
    public async Task WaitForPortAsync_OnlyALoopbackAddressAtFirst_WaitsForOneThatOthersReach()
    {
        // Arrange
        _ = docker.Engine;
        using var attempts = new SemaphoreSlim(0);
        await using var engine = await ConnectAsync(attempts);
        const string script =
            """
            nc -lk -s ::ffff:127.0.0.1 -p 80 -e true &
            while [ ! -f /go ]; do sleep 0.1; done
            exec nc -lk -s $(hostname -i) -p 80 -e true
            """;
        await using var container = await StartAsync(engine, script, "--publish", "80");
        await Eventually.IsTrueAsync(
            "the loopback address is open",
            async () => (await DockerCommand.RunAsync("exec", container.Id, "netstat", "-ltn")).Contains("127.0.0.1:80 ", StringComparison.Ordinal));

        // Act
        var waiting = container.WaitForPortAsync(80);
        await attempts.WaitAsync(Eventually.Limit);
        await attempts.WaitAsync(Eventually.Limit);
        var early = waiting.IsCompleted;
        await DockerCommand.RunAsync("exec", container.Id, "touch", "/go");
        await waiting;

        // Assert
        Assert.False(early);
        await ConnectAsOthersAsync(container, 80);
    }

    [Fact]
    public async Task WaitForPortAsync_PausedContainer_WaitsUntilItGoesOn()
    {
        // Arrange
        _ = docker.Engine;
        using var attempts = new SemaphoreSlim(0);
        await using var engine = await ConnectAsync(attempts);
        await using var container = await StartAsync(engine, "exec nc -lk -p 80 -e true");
        await DockerCommand.RunAsync("pause", container.Id);

        // Act
        var waiting = container.WaitForPortAsync(80);
        await attempts.WaitAsync(Eventually.Limit);
        await DockerCommand.RunAsync("unpause", container.Id);
        await waiting;

        // Assert
        await ConnectAsOthersAsync(container, 80);
    }

    [Fact]
    public async Task WaitForPortAsync_BeginsBetweenTwoRunsOfARestartPolicy_WaitsForTheNextRun()
    {
        // Arrange
        await using var container = await StartAsync(
            docker.Engine, "[ -f /ran ] || { touch /ran; exit 3; }; exec nc -lk -p 80 -e true", "--restart", "always");
        await Eventually.IsTrueAsync(
            "the first run has ended",
            async () => await DockerCommand.RunAsync("inspect", "--format", "{{.State.Restarting}} {{.RestartCount}}", container.Id) != "false 0");

        // Act
        await container.WaitForPortAsync(80);

        // Assert
        await ConnectAsOthersAsync(container, 80);
    }

    [Fact]
    public async Task WaitForPortAsync_ContainerCrashes_FailsWithItsExitCode()
    {
        // Arrange
        await using var container = await StartAsync(docker.Engine, "echo No license; sleep 1; exit 3");

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForPortAsync(80));

        // Assert
        Assert.Equal(3, exception.ExitCode);
        Assert.StartsWith(
            $"Container '{container.Name}' stopped with exit code 3 before it could listen on port 80.", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith("\nEnd of its log:\nNo license", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForPortAsync_ContainerWithoutCat_ThrowsAtOnce()
    {
        // Arrange: with this PATH the engine finds no program by its name.
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "--env", "PATH=/none", "alpine", "/bin/sleep", "600");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.WaitForPortAsync(80));

        // Assert
        Assert.StartsWith($"Container '{container.Name}' has no program 'cat'", exception.Message, StringComparison.Ordinal);
    }

    private static Task<DockerContainer> StartAsync(DockerEngine engine, string script, params string[] options) =>
        DockerCommand.StartContainerAsync(engine, [.. options, "alpine", "sh", "-c", script]);

    // Over the address at which other containers reach this one.
    private static Task ConnectAsOthersAsync(DockerContainer container, int port) =>
        DockerCommand.RunAsync("exec", container.Id, "sh", "-c", $"nc -z $(hostname -i) {port}");

    // The semaphore is released once for every attempt.
    private static Task<DockerEngine> ConnectAsync(SemaphoreSlim attempts) => DockerEngine.ConnectAsync(new DockerEngineOptions
    {
        Log = line =>
        {
            if (line.Contains("/exec: "))
                attempts.Release();
        },
    });
}
