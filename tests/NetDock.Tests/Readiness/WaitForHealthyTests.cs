using NetDock.Tests.Fakes;

namespace NetDock.Tests.Readiness;

public sealed class WaitForHealthyTests
{
    [Fact]
    public async Task WaitForHealthyAsync_CheckPassesAfterFailures_Returns()
    {
        // Arrange
        var fake = new FakeContainer { Health = "starting" };
        var inspect = fake.Inspect;
        var checks = new Queue<string>(["starting", "starting", "unhealthy", "healthy"]);
        fake.Inspect = cancellationToken =>
        {
            fake.Health = checks.Dequeue();
            return inspect(cancellationToken);
        };

        // Act
        await fake.Container.WaitForHealthyAsync().WaitAsync(Eventually.Limit);

        // Assert
        Assert.Empty(checks);
        Assert.True(await fake.IsWatchClosedAsync());
    }

    [Fact]
    public async Task WaitForHealthyAsync_NoHealthCheck_ThrowsAtOnce()
    {
        // Arrange
        var fake = new FakeContainer { Health = null };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => fake.Container.WaitForHealthyAsync().WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal("Container 'db' has no health check.", exception.Message);
    }
}
