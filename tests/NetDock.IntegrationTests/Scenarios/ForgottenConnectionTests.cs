using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Scenarios;

[Collection<StressCollection>]
public sealed class ForgottenConnectionTests(EngineFixture docker)
{
    [Fact]
    public async Task WaitUntilAsync_ConditionIsMetAtOnce_LeavesNoConnectionOpen()
    {
        // Arrange
        await using var container = await docker.Engine.CreateContainerAsync(TestContainer.Options("sleep", "600"));
        await container.StartAsync();
        using var connections = new OpenConnections();

        // Act: each wait ends while the connection on which it watches the container is still being opened.
        for (var i = 0; i < 10; i++)
            await container.WaitUntilAsync(_ => Task.FromResult(true));

        // Assert
        Assert.Equal(0, await connections.CountForgottenAsync());
    }
}
