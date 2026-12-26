using NetDock.IntegrationTests.Infrastructure;
using NetDock.Testing;

namespace NetDock.IntegrationTests.Testing;

public sealed class DockerFixtureTests(EngineFixture docker)
{
    [Fact]
    public async Task DisposeAsync_NetworkAndItsContainers_AreRemoved()
    {
        // Arrange
        _ = docker.Engine;
        var fixture = new Fixture("true");
        await fixture.InitializeAsync();
        var before = await fixture.FindAsync();

        // Act
        await fixture.DisposeAsync();

        // Assert
        Assert.Equal(3, before.Split('\n').Length);
        Assert.Empty(await fixture.FindAsync());
    }

    [Fact]
    public async Task InitializeAsync_StartFails_RemovesWhatIsThere()
    {
        // Arrange
        _ = docker.Engine;
        var fixture = new Fixture("false");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => fixture.InitializeAsync().AsTask());

        // Assert
        Assert.StartsWith("'false' in container ", exception.Message, StringComparison.Ordinal);
        Assert.Empty(await fixture.FindAsync());
    }

    // As when the time limit of a test framework for the start is over.
    [Fact]
    public async Task DisposeAsync_FixtureStillStarts_RemovesEverything()
    {
        // Arrange
        _ = docker.Engine;
        var fixture = new Fixture("true");
        var starting = fixture.InitializeAsync().AsTask();

        // Act
        await fixture.DisposeAsync();

        // Assert
        await starting;
        Assert.Empty(await fixture.FindAsync());
    }

    private sealed class Fixture(string command) : DockerFixture
    {
        private readonly string _network = TestRun.UniqueName("network");
        private readonly string _names = TestRun.UniqueName("fixture");

        /// <summary>What is still there, a line each.</summary>
        public async Task<string> FindAsync() => string.Join('\n', new[]
        {
            await DockerCommand.RunAsync("ps", "--all", "--format", "{{.Names}}", "--filter", $"name=^/{_names}-"),
            await DockerCommand.RunAsync("network", "ls", "--format", "{{.Name}}", "--filter", $"name=^{_network}$"),
        }.Where(l => l.Length > 0));

        protected override async Task StartAsync(DockerEngine docker)
        {
            var network = Own(await docker.CreateNetworkAsync(_network));
            var containers = await Task.WhenAll(new[] { "a", "b" }.Select(async part =>
            {
                var options = TestContainer.Options("sleep", "300") with { Name = $"{_names}-{part}", Network = network.Name };
                var container = Own(await docker.CreateContainerAsync(options));
                await container.StartAsync();
                return container;
            }));
            (await containers[0].ExecuteAsync([command])).EnsureSuccess();
        }
    }
}
