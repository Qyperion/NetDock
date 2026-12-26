using NetDock.Cli;
using NetDock.Containers;
using NetDock.Engine;
using NetDock.IntegrationTests.Infrastructure;

using System.Net;

namespace NetDock.IntegrationTests.Containers;

public sealed class ContainerLifecycleTests(EngineFixture docker)
{
    public static TheoryData<TimeSpan> LongTimeouts => [TimeSpan.FromSeconds(60), TimeSpan.FromDays(49), Timeout.InfiniteTimeSpan];

    [Fact]
    public async Task GetStateAsync_CreatedContainer_WasNeverStarted()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(docker.Engine, "--publish", "127.0.0.1::80", "alpine", "sleep", "600");

        // Act
        var state = await container.GetStateAsync();
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.GetHostEndpointAsync(80));

        // Assert
        Assert.Equal(new ContainerState { Status = ContainerStatus.Created }, state);
        Assert.Equal($"Container '{container.Name}' was never started, so 80/tcp is not open on the host.", exception.Message);
    }

    [Fact]
    public async Task StartAsync_CreatedContainer_RunsAndPublishesItsPort()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(
            docker.Engine, "--publish", "127.0.0.1::80", "--health-cmd", "true", "--health-interval", "10m", "alpine", "sleep", "600");

        // Act
        await container.StartAsync();
        await container.StartAsync();

        // Assert
        var state = await container.GetStateAsync();
        Assert.Equal(ContainerStatus.Running, state.Status);
        Assert.Equal(ContainerHealth.Starting, state.Health);
        Assert.NotNull(state.StartedAt);
        Assert.Null(state.FinishedAt);
        Assert.Null(state.ExitCode);
        Assert.Equal($"{await container.GetHostEndpointAsync(80)}", await DockerCommand.RunAsync("port", container.Id, "80/tcp"));
    }

    [Fact]
    public async Task KillAsync_RunningContainer_StopsAndCanStartAgain()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        var first = await container.GetStateAsync();

        // Act
        await container.KillAsync();
        await container.KillAsync();
        var killed = await container.GetStateAsync();
        await container.StartAsync();
        var second = await container.GetStateAsync();

        // Assert
        Assert.Equal(ContainerStatus.Exited, killed.Status);
        Assert.Equal(137, killed.ExitCode);
        Assert.True(killed.FinishedAt > first.StartedAt);
        Assert.Equal(ContainerStatus.Running, second.Status);
        Assert.True(second.StartedAt > killed.FinishedAt);
        Assert.Equal(killed.FinishedAt, second.FinishedAt);
        Assert.Null(second.ExitCode);
    }

    [Fact]
    public async Task StartAsync_AfterKill_KeepsTheFilesOfTheContainerButEmptiesTmpfs()
    {
        // Arrange
        var options = TestContainer.Options("sleep", "600") with { Tmpfs = new Dictionary<string, string> { ["/mem"] = "" } };
        await using var container = await docker.Engine.CreateContainerAsync(options);
        await container.StartAsync();
        await DockerCommand.RunAsync("exec", container.Id, "touch", "/mem/lost", "/srv/kept");

        // Act
        await container.KillAsync();
        await container.StartAsync();

        // Assert
        Assert.Equal("/srv/kept", await DockerCommand.RunAsync("exec", container.Id, "find", "/mem", "/srv", "-type", "f"));
    }

    [Fact]
    public async Task StopAsync_ProcessThatIgnoresTheSignal_IsKilledWhenTheTimeIsUp()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        await container.StopAsync(TimeSpan.FromSeconds(1));
        await container.StopAsync();

        // Assert
        var state = await container.GetStateAsync();
        Assert.Equal(ContainerStatus.Exited, state.Status);
        Assert.Equal(137, state.ExitCode);
    }

    [Theory]
    [MemberData(nameof(LongTimeouts))]
    public async Task StopAsync_ProcessNeedsLongerThanARequestMayTake_EndsByItself(TimeSpan timeout)
    {
        // Arrange
        const string script = "trap 'sleep 2; exit 5' TERM; echo Ready; while :; do sleep 0.1; done";
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "--stop-timeout", "1", "alpine", "sh", "-c", script);
        await container.WaitForLogAsync("Ready");
        var options = new DockerEngineOptions { RequestTimeout = TimeSpan.FromSeconds(1) };
        var endpoint = docker.Engine.Endpoint;
        var client = new EngineClient(EngineTransport.CreateHandler(endpoint), options, endpoint);
        await using var impatient = new DockerEngine(client, new DockerCli(options, endpoint), options, endpoint);

        // Act
        await new DockerContainer(impatient, container.Id, container.Name).StopAsync(timeout);

        // Assert
        Assert.Equal("exited 5", await DockerCommand.RunAsync("inspect", "--format", "{{.State.Status}} {{.State.ExitCode}}", container.Id));
    }

    [Fact]
    public async Task StopAsync_TimeoutThatCannotBeMeasured_LeavesTheContainerRunning()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("timeout", () => container.StopAsync(TimeSpan.MaxValue));

        // Assert
        Assert.Equal("running", await DockerCommand.RunAsync("inspect", "--format", "{{.State.Status}}", container.Id));
    }

    [Fact]
    public async Task RemoveAsync_RunningContainer_LeavesNothingBehind()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "--volume", "/data", "alpine", "sleep", "600");
        var volume = await TestContainer.GetVolumeAsync(container);
        Assert.NotEmpty(await TestContainer.FindVolumesAsync(volume));

        // Act
        await container.RemoveAsync();
        await container.RemoveAsync();

        // Assert
        Assert.Empty(await DockerCommand.RunAsync("ps", "--all", "--quiet", "--filter", $"id={container.Id}"));
        Assert.Empty(await TestContainer.FindVolumesAsync(volume));
        await container.StopAsync();
        await container.KillAsync();
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.StartAsync());
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
    }

    [Fact]
    public async Task RemoveAsync_SomebodyElseIsRemovingTheContainer_ReturnsWhenItIsGone()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        await await Task.WhenAny(Enumerable.Range(0, 4).Select(_ => container.RemoveAsync()));

        // Assert: the docker command would start too late to see a container that is still there.
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.GetStateAsync());
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
    }
}
