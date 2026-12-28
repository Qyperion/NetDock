namespace NetDock.IntegrationTests.Infrastructure;

public sealed class LeftoverNetworksTests(EngineFixture docker)
{
    [Fact]
    public async Task RemoveAsync_EmptyNetwork_IsGone()
    {
        // Arrange
        _ = docker.Engine;
        await using var name = new NetworkName();
        await name.CreateAsync();

        // Act
        var stuck = await LeftoverNetworks.RemoveAsync([name.Value]);

        // Assert
        Assert.Empty(stuck);
        Assert.Empty(await name.FindAsync());
    }

    [Fact]
    public async Task RemoveAsync_RunningContainerInTheNetwork_Fails()
    {
        // Arrange
        await using var name = new NetworkName();
        var id = await name.CreateAsync();
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "--network", name.Value, "alpine", "sleep", "600");

        // Act
        var exception = await Record.ExceptionAsync(() => LeftoverNetworks.RemoveAsync([name.Value]));

        // Assert
        Assert.Contains("has active endpoints", exception?.Message, StringComparison.Ordinal);
        Assert.Equal(id, await name.FindAsync());
        await container.RemoveAsync();
    }
}
