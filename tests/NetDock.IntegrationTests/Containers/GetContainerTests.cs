using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

using System.Net;

namespace NetDock.IntegrationTests.Containers;

public sealed class GetContainerTests(EngineFixture docker)
{
    [Fact]
    public async Task GetContainerAsync_NameIdOrItsBeginning_FindTheContainer()
    {
        // Arrange
        await using var existing = await DockerCommand.CreateContainerAsync(docker.Engine, "alpine");

        // Act
        DockerContainer[] found =
        [
            await docker.Engine.GetContainerAsync(existing.Name),
            await docker.Engine.GetContainerAsync(existing.Id),
            await docker.Engine.GetContainerAsync(existing.Id[..12]),
        ];

        // Assert
        Assert.All(found, c => Assert.Equal((existing.Id, existing.Name), (c.Id, c.Name)));
    }

    // The engine would find it.
    [Fact]
    public async Task GetContainerAsync_TooShortBeginningOfAnId_ThrowsNotFound()
    {
        // Arrange
        await using var existing = await DockerCommand.CreateContainerAsync(docker.Engine, "alpine");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.GetContainerAsync(existing.Id[..11]));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Contains($"The id of container '{existing.Name}' begins with it", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetContainerAsync_ContainerOfSomebodyElse_IsRemovedOnlyByRemoveAsync()
    {
        // Arrange
        await using var existing = await DockerCommand.CreateContainerAsync(docker.Engine, "alpine", "sleep", "600");
        var found = await docker.Engine.GetContainerAsync(existing.Name);
        await found.StartAsync();

        // Act
        await found.DisposeAsync();
        var afterDisposal = await DockerCommand.RunAsync("inspect", "--format", "{{.State.Status}}", existing.Id);
        await found.RemoveAsync();

        // Assert
        Assert.Equal("running", afterDisposal);
        Assert.Empty(await TestContainer.FindByNameAsync(existing.Name));
    }

    [Theory]
    [InlineData("no-such-container")]
    [InlineData("web/db?x=1#top %")]
    [InlineData("a%2Fb")]
    public async Task GetContainerAsync_UnknownName_ThrowsNotFound(string name)
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.GetContainerAsync(name));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal($"Docker failed to find container '{name}': No such container: {name}", exception.Message);
    }
}
