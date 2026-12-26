using NetDock.IntegrationTests.Infrastructure;

using System.Collections.Concurrent;
using System.Net;

namespace NetDock.IntegrationTests.Networks;

public sealed class DockerNetworkTests(EngineFixture docker)
{
    [Fact]
    public async Task CreateNetworkAsync_FreeName_CreatesABridgeUntilItIsDisposed()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new NetworkName();

        // Act
        await using var network = await engine.CreateNetworkAsync(name.Value);

        // Assert
        Assert.Equal(name.Value, network.Name);
        Assert.Equal(network.Id, await name.FindAsync());
        Assert.Equal("bridge", await DockerCommand.RunAsync("network", "inspect", "--format", "{{.Driver}}", network.Id));
        await network.DisposeAsync();
        Assert.Empty(await name.FindAsync());
    }

    [Fact]
    public async Task CreateNetworkAsync_TakenName_Throws()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new NetworkName();
        var id = await name.CreateAsync();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => engine.CreateNetworkAsync(name.Value));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.StartsWith($"Docker failed to create network '{name.Value}': ", exception.Message, StringComparison.Ordinal);
        Assert.Equal(id, await name.FindAsync());
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_ExistingNetwork_StaysWhenTheResultIsDisposed()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new NetworkName();
        var id = await name.CreateAsync();

        // Act
        var network = await engine.GetOrCreateNetworkAsync(name.Value);
        await network.DisposeAsync();

        // Assert
        Assert.Equal(id, network.Id);
        Assert.Equal(id, await name.FindAsync());
        await network.RemoveAsync();
        Assert.Empty(await name.FindAsync());
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_NameThatBeginsTheIdOfAnotherNetwork_CreatesItsOwn()
    {
        // Arrange
        var engine = docker.Engine;
        await using var otherName = new NetworkName();
        var other = await otherName.CreateAsync();
        await using var name = new NetworkName(other[..12]);

        // Act
        await using var network = await engine.GetOrCreateNetworkAsync(name.Value);

        // Assert
        Assert.NotEqual(other, network.Id);
        Assert.Equal(network.Id, await name.FindAsync());
    }

    [Fact]
    public async Task GetOrCreateNetworkAsync_CallsAtTheSameTimeOverSeveralConnections_ShareOneNetwork()
    {
        // Arrange
        _ = docker.Engine;
        await using var name = new NetworkName();
        var engines = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => DockerEngine.ConnectAsync()));

        // Act
        var networks = await Task.WhenAll(engines.Concat(engines).Select(e => e.GetOrCreateNetworkAsync(name.Value)));

        // Assert
        var id = await name.FindAsync();
        Assert.All(networks, n => Assert.Equal(id, n.Id));
        foreach (var network in networks)
            await network.DisposeAsync();

        Assert.Empty(await name.FindAsync());
        foreach (var engine in engines)
            await engine.DisposeAsync();
    }

    [Fact]
    public async Task DisposeAsync_RunningContainerInTheNetwork_KeepsItAndWritesToTheLog()
    {
        // Arrange
        _ = docker.Engine;
        var log = new ConcurrentQueue<string>();
        await using var name = new NetworkName();
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Log = log.Enqueue });
        var network = await engine.CreateNetworkAsync(name.Value);
        await using var container = await DockerCommand.StartContainerAsync(engine, "--network", name.Value, "alpine", "sleep", "600");

        // Act
        await network.DisposeAsync();

        // Assert
        Assert.Equal(network.Id, await name.FindAsync());
        Assert.Contains(log, l => l.StartsWith($"Docker failed to remove network '{name.Value}': ", StringComparison.Ordinal));

        var exception = await Assert.ThrowsAsync<DockerException>(() => network.RemoveAsync());
        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        await container.RemoveAsync();
        await network.RemoveAsync();
        Assert.Empty(await name.FindAsync());
    }

    [Fact]
    public async Task StartAsync_NetworkDoesNotExist_ThrowsNotFound()
    {
        // Arrange
        var options = TestContainer.Options("true") with { Network = TestRun.UniqueName("missing"), NetworkAliases = ["db"] };
        await using var container = await docker.Engine.CreateContainerAsync(options);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.StartAsync());

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Contains(options.Network, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateContainerAsync_NameAndAliases_AreKnownInTheNetwork()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new NetworkName();
        await using var network = await engine.CreateNetworkAsync(name.Value);
        var options = TestContainer.Options("sleep", "600") with { Network = network.Name };

        // Act
        await using var server = await engine.CreateContainerAsync(
            options with { Name = TestRun.UniqueName("server"), NetworkAliases = ["sql", "cache.local"] });
        await using var client = await engine.CreateContainerAsync(options);
        await server.StartAsync();
        await client.StartAsync();

        // Assert
        var address = await DockerCommand.RunAsync("inspect", "--format", "{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}", server.Id);
        foreach (var host in new[] { server.Name, "sql", "cache.local" })
            Assert.StartsWith(address, await DockerCommand.RunAsync("exec", client.Id, "getent", "hosts", host), StringComparison.Ordinal);
    }
}
