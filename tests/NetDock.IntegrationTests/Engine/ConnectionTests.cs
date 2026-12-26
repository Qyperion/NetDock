using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Engine;

public sealed class ConnectionTests(EngineFixture docker)
{
    [Fact]
    public async Task ConnectAsync_NoOptions_ReachesTheEngineOfTheDockerCommand()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(docker.Engine, "alpine");

        // Act
        await using var engine = await DockerEngine.ConnectAsync();

        // Assert
        await new DockerContainer(engine, container.Id, container.Name).InspectAsync(CancellationToken.None);
        Assert.Equal("localhost", engine.Host);
    }

    [Fact]
    public async Task ConnectAsync_GivenEndpoint_ReachesTheEngine()
    {
        // Arrange
        _ = docker.Engine;
        var endpoint = new Uri(OperatingSystem.IsWindows() ? "npipe:////./pipe/docker_engine" : "unix:///var/run/docker.sock");

        // Act
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = endpoint });

        // Assert
        Assert.Equal("localhost", engine.Host);
    }

    [Fact]
    public async Task GetStateAsync_ManyRequestsAtOnce_AreAllAnswered()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(docker.Engine, "alpine");

        // Act
        var states = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => container.GetStateAsync()));

        // Assert
        Assert.All(states, state => Assert.Equal(ContainerStatus.Created, state.Status));
    }
}
