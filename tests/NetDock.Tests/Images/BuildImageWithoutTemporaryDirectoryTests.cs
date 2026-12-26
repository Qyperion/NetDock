using NetDock.Images;
using NetDock.Tests.Fakes;

namespace NetDock.Tests.Images;

[Collection<ProcessStateCollection>]
public sealed class BuildImageWithoutTemporaryDirectoryTests : IDisposable
{
    private readonly FakeDocker _docker = new();
    private readonly EnvironmentVariables _environment = new();

    public void Dispose()
    {
        _environment.Dispose();
        _docker.Dispose();
    }

    [Fact]
    public async Task BuildImageAsync_TemporaryDirectoryIsAFile_ThrowsWithTheReasonAndBuildsNothing()
    {
        // Arrange
        _docker.With("a file");
        _environment[OperatingSystem.IsWindows() ? "TMP" : "TMPDIR"] = Path.Combine(_docker.DirectoryPath, "a file");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _docker.CreateEngine().BuildImageAsync(new ImageBuildOptions { Tag = "orders-api", ContextPath = _docker.DirectoryPath }));

        // Assert
        Assert.Equal(
            $"Docker failed to build image 'orders-api': a temporary directory cannot be created: {exception.InnerException?.Message}",
            exception.Message);
        Assert.IsAssignableFrom<IOException>(exception.InnerException);
        Assert.Empty(_docker.Calls);
    }
}
