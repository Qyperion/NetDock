using NetDock.Images;
using NetDock.IntegrationTests.Infrastructure;
using NetDock.Logs;

namespace NetDock.IntegrationTests.Scenarios;

public sealed class TlsTests(EngineFixture docker)
{
    [Fact]
    public async Task Scenario_EngineThatWantsACertificate_WorksLikeAnyOther()
    {
        // Arrange
        await using var proxy = new TlsProxy(docker.Engine);
        using var context = new BuildContext { ["Dockerfile"] = BuildContext.FromScratch };
        var image = new ImageBuildOptions { Tag = TestRun.UniqueName("image"), ContextPath = context.DirectoryPath };

        // Act
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions
        {
            Endpoint = new Uri(proxy.Address),
            CertificateDirectory = proxy.CertificateDirectory,
        });
        await using var container = await engine.CreateContainerAsync(
            TestContainer.Options("sh", "-c", "echo first; until [ -f /go ]; do sleep 0.1; done; echo last; exit 3"));
        await container.StartAsync();
        var log = container.ReadLogsAsync(new LogOptions { Follow = true }).Select(l => l.Text).ToListAsync().AsTask();
        await container.WaitForLogAsync("first");
        var command = await container.ExecuteAsync(["touch", "/go"]);
        var exitCode = await container.WaitForExitAsync();
        var built = await engine.BuildImageAsync(image);

        // Assert
        Assert.Equal(0, command.ExitCode);
        Assert.Equal(3, exitCode);
        Assert.Equal(["first", "last"], await log.WaitAsync(Eventually.Limit));
        Assert.Equal("first\nlast", await DockerCommand.RunAsync("logs", container.Id));
        Assert.Equal(await DockerCommand.RunAsync("image", "inspect", "--format", "{{.Id}}", image.Tag), built.Id);

        // Act
        await container.RemoveAsync();

        // Assert
        Assert.Empty(await TestContainer.FindByNameAsync(container.Name));
    }
}
