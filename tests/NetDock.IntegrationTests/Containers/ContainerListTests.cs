using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Containers;

public sealed class ContainerListTests(EngineFixture docker)
{
    private readonly string _purpose = TestRun.UniqueName("purpose");

    [Fact]
    public async Task ListContainersAsync_Labels_FindRunningAndStoppedContainers()
    {
        // Arrange
        await using var running = await DockerCommand.CreateContainerAsync(docker.Engine, "--label", $"purpose={_purpose}", "alpine", "sleep", "600");
        await using var created = await DockerCommand.CreateContainerAsync(docker.Engine, "--label", $"purpose={_purpose}", "alpine");
        await using var other = await DockerCommand.CreateContainerAsync(docker.Engine, "--label", $"purpose={_purpose}2", "alpine");
        await running.StartAsync();

        // Act
        var found = await docker.Engine.ListContainersAsync(new ContainerFilter { Labels = { ["purpose"] = _purpose, [TestRun.LabelName] = TestRun.Id } });
        var all = await docker.Engine.ListContainersAsync();

        // Assert
        ContainerSummary[] expected =
        [
            new(running.Id, running.Name, "alpine", ContainerStatus.Running),
            new(created.Id, created.Name, "alpine", ContainerStatus.Created),
        ];
        Assert.Equal(expected.OrderBy(c => c.Id), found.OrderBy(c => c.Id));
        Assert.All(expected, c => Assert.Contains(c, all));
        Assert.Contains(all, c => c.Id == other.Id);
    }

    [Fact]
    public async Task ListContainersAsync_Network_TakesItsNameAndNotTheBeginningOfItsId()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new NetworkName();
        var id = await name.CreateAsync();
        await using var container = await DockerCommand.StartContainerAsync(engine, "--network", name.Value, "alpine", "sleep", "600");

        // Act
        var byName = await engine.ListContainersAsync(new ContainerFilter { Network = name.Value });
        var byId = await engine.ListContainersAsync(new ContainerFilter { Network = id[..12] });

        // Assert
        Assert.Equal(container.Id, Assert.Single(byName).Id);
        Assert.Empty(byId);
    }

    [Fact]
    public async Task RemoveContainersAsync_Network_RemovesItsContainersWithTheirVolumes()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new NetworkName();
        await name.CreateAsync();
        await using var running = await DockerCommand.CreateContainerAsync(
            engine, "--network", name.Value, "--volume", "/data", "alpine", "sleep", "600");
        await using var created = await DockerCommand.CreateContainerAsync(engine, "--network", name.Value, "--volume", "/data", "alpine");
        await using var other = await DockerCommand.CreateContainerAsync(engine, "alpine");
        await running.StartAsync();
        string[] volumes = [await TestContainer.GetVolumeAsync(running), await TestContainer.GetVolumeAsync(created)];

        // Act
        var removed = await engine.RemoveContainersAsync(new ContainerFilter { Network = name.Value });
        var again = await engine.RemoveContainersAsync(new ContainerFilter { Network = name.Value });

        // Assert
        Assert.Equal(2, removed);
        Assert.Equal(0, again);
        Assert.Empty(await TestContainer.FindByNameAsync(running.Name));
        Assert.Empty(await TestContainer.FindByNameAsync(created.Name));
        Assert.Equal(other.Id, await TestContainer.FindByNameAsync(other.Name));
        Assert.Empty(await TestContainer.FindVolumesAsync(volumes));
    }

    [Fact]
    public async Task RemoveContainersAsync_TwoCallsAtTheSameTime_CountEveryContainerOnce()
    {
        // Arrange
        var engine = docker.Engine;
        var options = TestContainer.Options("sleep", "600") with
        {
            Labels = new Dictionary<string, string> { ["purpose"] = _purpose, [TestRun.LabelName] = TestRun.Id },
        };
        await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ => await (await engine.CreateContainerAsync(options)).StartAsync()));
        var filter = new ContainerFilter { Labels = { ["purpose"] = _purpose } };

        // Act
        var removed = await Task.WhenAll(engine.RemoveContainersAsync(filter), engine.RemoveContainersAsync(filter));

        // Assert
        Assert.Equal(6, removed.Sum());
        Assert.Empty(await DockerCommand.RunAsync("ps", "--all", "--quiet", "--filter", $"label=purpose={_purpose}"));
    }
}
