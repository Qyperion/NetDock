using NetDock.Containers;
using NetDock.Engine;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Engine;

public sealed class OpenedAnswerTests(EngineFixture docker)
{
    [Fact]
    public async Task OpenAsync_LogThatOutlastsTheRequestTimeout_IsReadToItsEnd()
    {
        // Arrange: on a busy machine a start can take longer than the short timeout.
        await using var container = await DockerCommand.CreateContainerAsync(
            docker.Engine, "--tty", "alpine", "sh", "-c", "echo first; sleep 4; echo last");
        await using var impatient = await DockerEngine.ConnectAsync(new DockerEngineOptions { RequestTimeout = TimeSpan.FromSeconds(3) });
        await container.StartAsync();

        // Act
        using var answer = await impatient.Client.OpenAsync(Follow(container), CancellationToken.None);
        var log = await answer.Content.ReadAsStringAsync();

        // Assert
        Assert.Equal("first\r\nlast\r\n", log);
    }

    [Fact]
    public async Task OpenAsync_SilentLog_ReturnsAtOnceAndItsReadingCanBeCancelled()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        using var cancellation = new CancellationTokenSource();

        // Act
        using var answer = await docker.Engine.Client.OpenAsync(Follow(container), CancellationToken.None).WaitAsync(Eventually.Limit);
        await using var body = await answer.Content.ReadAsStreamAsync();
        var reading = body.ReadAsync(new byte[1], cancellation.Token).AsTask();
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(200));

        // Assert
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Eventually.Limit));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    private static EngineRequest Follow(DockerContainer container) =>
        new(HttpMethod.Get, $"containers/{container.Id}/logs?follow=true&stdout=true&stderr=true", $"read the log of container '{container.Name}'");
}
