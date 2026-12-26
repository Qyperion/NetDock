using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.IntegrationTests.Containers;

public sealed class GetOrCreateContainerTests(EngineFixture docker)
{
    private const string Inspect = "{{.State.StartedAt}} {{.State.Status}}";

    [Fact]
    public async Task GetOrCreateContainerAsync_NextRunWithTheSameOptions_FindsTheContainerStillRunning()
    {
        // Arrange
        var options = Options("while true; do echo ready; exec sleep 300; done");
        var first = await docker.Engine.GetOrCreateContainerAsync(options);
        var isNew = (await first.GetStateAsync()).Status == ContainerStatus.Created;
        await first.StartAsync();
        await first.WaitForLogAsync("ready");
        await first.DisposeAsync();
        var before = await DockerCommand.RunAsync("inspect", "--format", Inspect, first.Id);

        // Act
        await using var nextRun = await DockerEngine.ConnectAsync();
        var second = await nextRun.GetOrCreateContainerAsync(options);
        await second.StartAsync();
        await second.WaitForLogAsync("ready");
        await second.DisposeAsync();

        // Assert
        Assert.True(isNew);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(before, await DockerCommand.RunAsync("inspect", "--format", Inspect, first.Id));
        await second.RemoveAsync();
        Assert.Empty(await TestContainer.FindByNameAsync(options.Name!));
    }

    // The engine adds to what it is asked for, for example the variables of the image and an address to every port.
    [Fact]
    public async Task GetOrCreateContainerAsync_EveryOptionIsSet_FindsTheContainer()
    {
        // Arrange
        _ = docker.Engine;
        await using var network = new NetworkName();
        await using var volume = new VolumeName();
        await network.CreateAsync();
        var options = Options("sleep 300") with
        {
            Environment = new Dictionary<string, string> { ["TEXT"] = "two  words \"quoted\" \\ $HOME ї", ["EMPTY"] = "" },
            Entrypoint = ["/bin/sh", "-c"],
            Ports = [new PortBinding(80), new PortBinding(53) { Protocol = PortProtocol.Udp, HostAddress = IPAddress.Loopback }],
            Network = network.Value,
            NetworkAliases = ["cache"],
            Tmpfs = new Dictionary<string, string> { ["/scratch"] = "size=1m" },
            BindMounts = [new BindMount(Path.GetTempPath(), "/tests") { ReadOnly = true }],
            Volumes = [new VolumeMount(volume.Value, "/data")],
            Ulimits = [new Ulimit("nofile", 1024, 4096)],
            User = "1000",
            WorkingDirectory = "/tmp",
            ConfigureRequest = request => request["HostConfig"]!["RestartPolicy"] = new JsonObject { ["Name"] = "unless-stopped" },
        };
        var first = await docker.Engine.GetOrCreateContainerAsync(options);
        await first.StartAsync();

        // Act
        var running = await docker.Engine.GetOrCreateContainerAsync(options);
        await first.KillAsync();
        var stopped = await docker.Engine.GetOrCreateContainerAsync(options);

        // Assert
        Assert.Equal((first.Id, first.Id), (running.Id, stopped.Id));
        await first.RemoveAsync();
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_OtherSettings_ThrowsOrReplacesTheContainer()
    {
        // Arrange
        var options = Options("sleep 300");
        var first = await docker.Engine.GetOrCreateContainerAsync(options);
        var changed = options with { Environment = new Dictionary<string, string> { ["MODE"] = "test" } };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.GetOrCreateContainerAsync(changed));
        var existing = await TestContainer.FindByNameAsync(options.Name!);
        var second = await docker.Engine.GetOrCreateContainerAsync(changed with { ReplaceExisting = true });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("it was created with other settings: Env. ", exception.Message, StringComparison.Ordinal);
        Assert.Equal(first.Id, existing);
        Assert.Equal(second.Id, await TestContainer.FindByNameAsync(options.Name!));
        await second.RemoveAsync();
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_TagWasGivenToAnotherImage_ThrowsUntilItLeadsBack()
    {
        // Arrange
        _ = docker.Engine;
        var tag = $"{TestRun.UniqueName("image")}:test";
        await DockerCommand.TagAsync("alpine", tag);
        try
        {
            var options = Options("sleep 300") with { Image = tag };
            var first = await docker.Engine.GetOrCreateContainerAsync(options);

            // Act
            await DockerCommand.TagAsync("redis:alpine", tag);
            var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.GetOrCreateContainerAsync(options));
            await DockerCommand.TagAsync("alpine", tag);
            var second = await docker.Engine.GetOrCreateContainerAsync(options);

            // Assert
            Assert.Contains($"its image is not the one that '{tag}' is now. ", exception.Message, StringComparison.Ordinal);
            Assert.Equal(first.Id, second.Id);
            await second.RemoveAsync();
        }
        finally
        {
            await DockerCommand.RunAsync("rmi", tag);
        }
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_ContainerOfTheDockerCommand_IsNotTaken()
    {
        // Arrange
        _ = docker.Engine;
        var options = Options("sleep 300");
        var id = await DockerCommand.RunAsync("create", "--name", options.Name!, "--label", TestRun.Label, "alpine", "sleep", "300");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.GetOrCreateContainerAsync(options));

        // Assert
        Assert.Contains("it was not created by GetOrCreateContainerAsync, so its settings are unknown. ", exception.Message, StringComparison.Ordinal);
        Assert.Equal(id, await TestContainer.FindByNameAsync(options.Name!));
    }

    // Docker does not remove the network of a running container, but it does that of a stopped one, which then never starts again.
    [Fact]
    public async Task GetOrCreateContainerAsync_NetworkWasCreatedAnew_ReplacesTheStoppedContainer()
    {
        // Arrange
        _ = docker.Engine;
        await using var network = new NetworkName();
        await network.CreateAsync();
        var options = Options("sleep 300") with { Network = network.Value };
        var first = await docker.Engine.GetOrCreateContainerAsync(options);
        await first.StartAsync();
        await first.KillAsync();
        await DockerCommand.RunAsync("network", "rm", network.Value);
        await network.CreateAsync();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.GetOrCreateContainerAsync(options));
        var second = await docker.Engine.GetOrCreateContainerAsync(options with { ReplaceExisting = true });
        await second.StartAsync();

        // Assert
        Assert.Contains($"its network '{network.Value}' was removed, so it cannot start again. ", exception.Message, StringComparison.Ordinal);
        Assert.NotEqual(first.Id, second.Id);
        await second.RemoveAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOrCreateContainerAsync_CallsAtTheSameTimeOverSeveralConnections_GetOneContainer(bool replaceExisting)
    {
        // Arrange
        var engine = docker.Engine;
        var options = Options("sleep 300");
        if (replaceExisting)
            await engine.GetOrCreateContainerAsync(options with { User = "1000" });

        var engines = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => DockerEngine.ConnectAsync()));

        // Act
        var containers = await Task.WhenAll(
            engines.Select(e => e.GetOrCreateContainerAsync(options with { ReplaceExisting = replaceExisting })));

        // Assert
        Assert.Equal(await TestContainer.FindByNameAsync(options.Name!), Assert.Single(containers.Select(c => c.Id).Distinct()));
        await containers[0].RemoveAsync();
        foreach (var other in engines)
            await other.DisposeAsync();
    }

    private static ContainerOptions Options(string script) =>
        TestContainer.Options("sh", "-c", script) with { Name = TestRun.UniqueName("kept") };
}
