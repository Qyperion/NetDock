using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

using System.Net;

namespace NetDock.IntegrationTests.Containers;

public sealed class ContainerPauseTests(EngineFixture docker)
{
    [Fact]
    public async Task PauseAsync_RunningContainer_IsPausedUntilUnpauseAsync()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        await container.PauseAsync();
        await container.PauseAsync();
        var paused = await GetStatusAsync(container);
        await container.UnpauseAsync();
        await container.UnpauseAsync();

        // Assert
        Assert.Equal("paused", paused);
        Assert.Equal("running", await GetStatusAsync(container));
    }

    [Fact]
    public async Task PauseAsync_StoppedContainer_Throws()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        await container.KillAsync();

        // Act
        var pausing = await Assert.ThrowsAsync<DockerException>(() => container.PauseAsync());
        var unpausing = await Assert.ThrowsAsync<DockerException>(() => container.UnpauseAsync());

        // Assert
        Assert.StartsWith($"Docker failed to pause container '{container.Name}': ", pausing.Message, StringComparison.Ordinal);
        Assert.StartsWith($"Docker failed to unpause container '{container.Name}': ", unpausing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PauseAsync_WebServer_AnswersOnlyWhenItGoesOn()
    {
        // Arrange
        await using var container = await docker.Engine.CreateContainerAsync(TinyWebServer.Options);
        await container.StartAsync();
        await container.WaitForHttpAsync(80, TinyWebServer.PathOf(container));
        var endpoint = await container.GetHostEndpointAsync(80);
        using var http = new HttpClient();

        // Act
        await container.PauseAsync();
        var request = http.GetAsync($"http://{endpoint}{TinyWebServer.PathOf(container)}");
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        var early = request.IsCompleted;
        await container.UnpauseAsync();
        using var answer = await request.WaitAsync(Eventually.Limit);

        // Assert
        Assert.False(early);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
    }

    [Fact]
    public async Task StartAsync_PausedContainer_ThrowsAndSaysWhatToDoInstead()
    {
        // Arrange
        await using var container = await StartPausedAsync();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.StartAsync());

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal(
            $"Docker failed to start container '{container.Name}': cannot start a paused container, try unpause instead", exception.Message);
    }

    [Fact]
    public async Task ExecuteAsync_PausedContainer_Throws()
    {
        // Arrange
        await using var container = await StartPausedAsync();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.ExecuteAsync(["true"]));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("is paused", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopAsync_PausedContainer_LetsTheProcessEndByItself()
    {
        // Arrange
        const string script = "trap 'exit 5' TERM; echo Ready; while :; do sleep 0.1; done";
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sh", "-c", script);
        await container.WaitForLogAsync("Ready");
        await container.PauseAsync();

        // Act
        await container.StopAsync(TimeSpan.FromMinutes(1));

        // Assert
        Assert.Equal("exited 5", await DockerCommand.RunAsync("inspect", "--format", "{{.State.Status}} {{.State.ExitCode}}", container.Id));
    }

    [Fact]
    public async Task KillAsync_PausedContainer_StopsItAndItCanStartAgain()
    {
        // Arrange
        await using var container = await StartPausedAsync();

        // Act
        await container.KillAsync();
        var killed = await GetStatusAsync(container);
        await container.StartAsync();

        // Assert
        Assert.Equal("exited", killed);
        Assert.Equal("running", await GetStatusAsync(container));
    }

    [Fact]
    public async Task DisposeAsync_PausedContainer_RemovesIt()
    {
        // Arrange
        var container = await StartPausedAsync();

        // Act
        await container.DisposeAsync();

        // Assert
        Assert.Empty(await TestContainer.FindByNameAsync(container.Name));
    }

    private async Task<DockerContainer> StartPausedAsync()
    {
        var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        await container.PauseAsync();
        return container;
    }

    private static Task<string> GetStatusAsync(DockerContainer container) =>
        DockerCommand.RunAsync("inspect", "--format", "{{.State.Status}}", container.Id);
}
