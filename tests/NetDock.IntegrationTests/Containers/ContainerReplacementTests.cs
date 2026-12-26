using NetDock.IntegrationTests.Infrastructure;

using System.Net;

namespace NetDock.IntegrationTests.Containers;

public sealed class ContainerReplacementTests(EngineFixture docker)
{
    [Fact]
    public async Task CreateContainerAsync_TakenName_ThrowsAndKeepsTheContainer()
    {
        // Arrange
        await using var existing = await DockerCommand.CreateContainerAsync(docker.Engine, "alpine");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => docker.Engine.CreateContainerAsync(TestContainer.Options() with { Name = existing.Name }));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.StartsWith($"Docker failed to create container '{existing.Name}': ", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"\"/{existing.Name}\" is already in use", exception.Message, StringComparison.Ordinal);
        Assert.Equal(existing.Id, await TestContainer.FindByNameAsync(existing.Name));
    }

    [Fact]
    public async Task CreateContainerAsync_ReplaceExisting_TakesTheNameOfARunningContainer()
    {
        // Arrange
        await using var existing = await DockerCommand.StartContainerAsync(docker.Engine, "--volume", "/data", "alpine", "sleep", "600");
        var volume = await TestContainer.GetVolumeAsync(existing);

        // Act
        await using var container = await docker.Engine.CreateContainerAsync(
            TestContainer.Options() with { Name = existing.Name, ReplaceExisting = true });

        // Assert
        Assert.NotEqual(existing.Id, container.Id);
        Assert.Equal(container.Id, await TestContainer.FindByNameAsync(existing.Name));
        Assert.Empty(await TestContainer.FindVolumesAsync(volume));

        await existing.DisposeAsync();
        Assert.Equal(container.Id, await TestContainer.FindByNameAsync(existing.Name));
    }

    [Fact]
    public async Task CreateContainerAsync_SomebodyElseRemovesTheContainerAtThatMoment_TakesTheName()
    {
        // Arrange
        var name = TestRun.UniqueName("container");
        var options = TestContainer.Options("sleep", "600") with { Name = name, ReplaceExisting = true };
        var container = await docker.Engine.CreateContainerAsync(options);
        for (var round = 0; round < 5; round++)
        {
            await container.StartAsync();

            // Act
            var removal = container.RemoveAsync();
            await Task.Delay(TimeSpan.FromMilliseconds(40 * round));
            container = await docker.Engine.CreateContainerAsync(options);
            await removal;

            // Assert
            Assert.Equal(container.Id, await TestContainer.FindByNameAsync(name));
        }

        await container.DisposeAsync();
    }
}
