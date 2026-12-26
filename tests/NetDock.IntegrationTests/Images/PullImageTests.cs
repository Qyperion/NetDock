using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Images;

public sealed class PullImageTests(EngineFixture docker)
{
    [Fact]
    public async Task PullImageAsync_SmallImage_IsInTheEngineAfterwards()
    {
        // Arrange: the image stays, because another run may be pulling it at the same time.
        const string image = "hello-world:linux";
        var engine = docker.Engine;

        // Act
        await Task.WhenAll(engine.PullImageAsync(image), engine.PullImageAsync(image));

        // Assert
        Assert.NotEmpty(await DockerCommand.RunAsync("image", "ls", "--quiet", image));
    }

    [Theory]
    [InlineData("127.0.0.1:1/none", "connection refused")]
    [InlineData("--help", "invalid reference format")]
    public async Task PullImageAsync_ImageThatCannotBePulled_ThrowsWithTheReason(string image, string reason)
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.PullImageAsync(image));

        // Assert
        Assert.StartsWith($"Docker failed to pull image '{image}': exit code 1.\n", exception.Message, StringComparison.Ordinal);
        Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
    }
}
