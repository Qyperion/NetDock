using NetDock.Images;
using NetDock.IntegrationTests.Infrastructure;

using System.Collections.Concurrent;

namespace NetDock.IntegrationTests.Engine;

[Collection<ProcessStateCollection>]
public sealed class GivenEndpointTests(EngineFixture docker)
{
    [Fact]
    public async Task BuildImageAsync_GivenEndpointWhileDockerHostNamesAnother_BuildsInTheGivenOne()
    {
        // Arrange
        _ = docker.Engine;
        var log = new ConcurrentQueue<string>();
        var endpoint = new Uri(OperatingSystem.IsWindows() ? "npipe://./pipe/docker_engine" : "unix:///var/run/docker.sock");
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = endpoint, Log = log.Enqueue });
        using var context = new BuildContext { ["Dockerfile"] = BuildContext.FromScratch };
        var options = new ImageBuildOptions { Tag = TestRun.UniqueName("image"), ContextPath = context.DirectoryPath };

        // Act
        using (var environment = new EnvironmentVariables())
        {
            environment["DOCKER_HOST"] = "tcp://127.0.0.1:1";
            await engine.BuildImageAsync(options);
        }

        // Assert
        Assert.NotEmpty(await DockerCommand.RunAsync("image", "ls", "--quiet", options.Tag));
        Assert.Contains(log, l => l.StartsWith("docker build ", StringComparison.Ordinal));
    }
}
