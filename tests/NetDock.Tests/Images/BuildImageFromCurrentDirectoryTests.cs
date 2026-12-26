using NetDock.Images;
using NetDock.Tests.Fakes;

namespace NetDock.Tests.Images;

[Collection<ProcessStateCollection>]
public sealed class BuildImageFromCurrentDirectoryTests : IDisposable
{
    private readonly FakeDocker _docker = new("--context");
    private readonly string _currentDirectory = Environment.CurrentDirectory;

    public BuildImageFromCurrentDirectoryTests() => Environment.CurrentDirectory = Path.GetDirectoryName(_docker.DirectoryPath)!;

    public void Dispose()
    {
        Environment.CurrentDirectory = _currentDirectory;
        _docker.Dispose();
    }

    [Fact]
    public async Task BuildImageAsync_ContextAndTagThatLookLikeOptions_AreNone()
    {
        // Act
        await _docker.CreateEngine().BuildImageAsync(new ImageBuildOptions { Tag = "--push", ContextPath = "--context", Dockerfile = "Dockerfile" });

        // Assert
        var call = Assert.Single(_docker.Calls);
        Assert.Equal("--push", call.ArgumentAfter("--tag"));
        Assert.Equal(Path.Combine(_docker.DirectoryPath, "Dockerfile"), call.ArgumentAfter("--file"));
        Assert.Equal(_docker.DirectoryPath, call.Arguments[^1]);
    }
}
