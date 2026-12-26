using NetDock.Compose;
using NetDock.Containers;
using NetDock.Logs;
using NetDock.Tests.Fakes;

namespace NetDock.Tests;

public sealed class NullArgumentTests
{
    [Fact]
    public async Task PublicMethods_NullOrEmptyArgument_ThrowAndSendNothing()
    {
        // Arrange
        var handler = new FakeEngineHandler();
        var puller = new FakeImagePuller();
        await using var engine = handler.CreateEngine(pullAsync: puller.PullAsync);
        var container = new DockerContainer(engine, "c1", "db");
        var project = new DockerComposeProject(engine, "orders");

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>("options", () => engine.BuildImageAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("options", () => engine.CreateContainerAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("options", () => engine.GetOrCreateContainerAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("idOrName", () => engine.GetContainerAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("filter", () => engine.RemoveContainersAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("name", () => engine.CreateNetworkAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("name", () => engine.GetOrCreateNetworkAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("name", () => engine.CreateVolumeAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("name", () => engine.GetOrCreateVolumeAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("options", () => engine.StartComposeProjectAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("service", () => project.GetContainerAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>("service", () => project.GetContainerAsync(" "));
        await Assert.ThrowsAsync<ArgumentNullException>("command", () => container.ExecuteAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("path", () => container.WaitForHttpAsync(80, null!));
        await Assert.ThrowsAsync<ArgumentNullException>("condition", () => container.WaitUntilAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("hostPath", () => container.CopyToAsync(null!, "/file"));
        await Assert.ThrowsAsync<ArgumentNullException>("containerPath", () => container.CopyToAsync("file", null!));
        await Assert.ThrowsAsync<ArgumentNullException>("containerPath", () => container.CopyFromAsync(null!, "file"));
        await Assert.ThrowsAsync<ArgumentNullException>("hostPath", () => container.CopyFromAsync("/file", null!));
        await Assert.ThrowsAsync<ArgumentNullException>("containerPath", () => container.WriteFileAsync(null!, "text"));
        await Assert.ThrowsAsync<ArgumentNullException>("content", () => container.WriteFileAsync("/file", (string)null!));
        await Assert.ThrowsAsync<ArgumentNullException>("containerPath", () => container.ReadFileAsync(null!));

        await Assert.ThrowsAsync<ArgumentNullException>("image", () => engine.PullImageAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>("text", () => container.WaitForLogAsync((string)null!));
        await Assert.ThrowsAsync<ArgumentException>("text", () => container.WaitForLogAsync(""));
        await Assert.ThrowsAsync<ArgumentNullException>("isReady", () => container.WaitForLogAsync((Func<LogLine, bool>)null!));

        Assert.Empty(handler.Requests);
        Assert.Empty(puller.Images);
    }
}
