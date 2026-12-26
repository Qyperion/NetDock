using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;
using NetDock.Volumes;

using System.Collections.Concurrent;
using System.Net;

namespace NetDock.IntegrationTests.Volumes;

public sealed class DockerVolumeTests(EngineFixture docker)
{
    [Fact]
    public async Task CreateVolumeAsync_FreeName_CreatesAVolumeUntilItIsDisposed()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new VolumeName();

        // Act
        await using var volume = await engine.CreateVolumeAsync(name.Value);

        // Assert
        Assert.Equal(name.Value, volume.Name);
        Assert.Equal(name.Value, await name.FindAsync());
        await volume.DisposeAsync();
        Assert.Empty(await name.FindAsync());
    }

    [Fact]
    public async Task CreateVolumeAsync_TakenName_ThrowsAndKeepsTheVolume()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new VolumeName();
        await name.CreateAsync();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => engine.CreateVolumeAsync(name.Value));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal(name.Value, await name.FindAsync());
    }

    [Fact]
    public async Task CreateVolumeAsync_CallsAtTheSameTimeOverSeveralConnections_OnlyOneSucceeds()
    {
        // Arrange
        _ = docker.Engine;
        await using var name = new VolumeName();
        var engines = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => DockerEngine.ConnectAsync()));

        // Act
        var volumes = await Task.WhenAll(engines.Concat(engines).Select(TryCreateAsync));

        // Assert
        var volume = Assert.Single(volumes, v => v is not null)!;
        Assert.Equal(name.Value, await name.FindAsync());
        await volume.DisposeAsync();
        Assert.Empty(await name.FindAsync());
        foreach (var engine in engines)
            await engine.DisposeAsync();

        async Task<DockerVolume?> TryCreateAsync(DockerEngine engine)
        {
            try
            {
                return await engine.CreateVolumeAsync(name.Value);
            }
            catch (DockerException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
            {
                return null;
            }
        }
    }

    [Fact]
    public async Task GetOrCreateVolumeAsync_ExistingVolume_StaysWhenTheResultIsDisposed()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new VolumeName();
        await name.CreateAsync();

        // Act
        var volume = await engine.GetOrCreateVolumeAsync(name.Value);
        await volume.DisposeAsync();

        // Assert
        Assert.Equal(name.Value, await name.FindAsync());
        await volume.RemoveAsync();
        Assert.Empty(await name.FindAsync());
    }

    [Fact]
    public async Task DisposeAsync_VolumeOfSomebodyElseHasTheNameByNow_KeepsIt()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new VolumeName();
        var volume = await engine.CreateVolumeAsync(name.Value);
        await DockerCommand.RunAsync("volume", "rm", name.Value);
        await name.CreateAsync();

        // Act
        await volume.DisposeAsync();

        // Assert
        Assert.Equal(name.Value, await name.FindAsync());
    }

    [Fact]
    public async Task DisposeAsync_StoppedContainerHasTheVolume_KeepsItAndReportsWhy()
    {
        // Arrange
        _ = docker.Engine;
        var failures = new ConcurrentQueue<DockerException>();
        await using var name = new VolumeName();
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { CleanupFailed = failures.Enqueue });
        var volume = await engine.CreateVolumeAsync(name.Value);
        await using var container = await DockerCommand.CreateContainerAsync(engine, "--volume", $"{name.Value}:/data", "alpine");

        // Act
        await volume.DisposeAsync();

        // Assert
        var failure = Assert.Single(failures);
        Assert.Equal(HttpStatusCode.Conflict, failure.StatusCode);
        Assert.StartsWith($"Docker failed to remove volume '{name.Value}': ", failure.Message, StringComparison.Ordinal);
        Assert.Contains(container.Id, failure.Message, StringComparison.Ordinal);
        Assert.Equal(name.Value, await name.FindAsync());
    }

    [Fact]
    public async Task CreateContainerAsync_Volume_KeepsFilesForTheNextContainer()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new VolumeName();
        await using var volume = await engine.CreateVolumeAsync(name.Value);
        var writer = TestContainer.Options("sh", "-c", "echo kept > /data/file") with { Volumes = [new VolumeMount(volume.Name, "/data")] };
        var reader = TestContainer.Options("sh", "-c", "cat /old/file; echo x > /old/file || echo read-only") with
        {
            Volumes = [new VolumeMount(volume.Name, "/old") { ReadOnly = true }],
        };

        // Act
        await TestContainer.RunAsync(engine, writer);
        var output = await TestContainer.RunAsync(engine, reader);

        // Assert
        Assert.Equal("kept\nread-only", output);
    }

    [Fact]
    public async Task CreateContainerAsync_VolumeThatDoesNotExist_IsCreatedAndStaysWithoutTheContainer()
    {
        // Arrange
        var engine = docker.Engine;
        await using var name = new VolumeName();
        var options = TestContainer.Options("touch", "/data/file") with { Volumes = [new VolumeMount(name.Value, "/data")] };

        // Act
        await TestContainer.RunAsync(engine, options);

        // Assert
        Assert.Equal(name.Value, await name.FindAsync());
    }
}
