using NetDock.Cli;
using NetDock.Tests.Engine;
using NetDock.Tests.Fakes;

using System.Collections.ObjectModel;

namespace NetDock.Tests.Cli;

[Collection<ProcessStateCollection>]
public sealed class DockerInPathTests : IDisposable
{
    private readonly FakeDocker _docker = new();
    private readonly EnvironmentVariables _environment = new();
    private readonly string _oldDirectory = Environment.CurrentDirectory;

    // Not in the temporary directory: some machines let no program run from there.
    private readonly DirectoryInfo _root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"docker-path-{Guid.NewGuid():N}"));
    private readonly string _inPath;

    public DockerInPathTests()
    {
        _inPath = _root.CreateSubdirectory("in path").FullName;
        Environment.CurrentDirectory = _root.CreateSubdirectory("current").FullName;
        // Some shells set it, and then Windows does not look in the current directory.
        _environment["NoDefaultCurrentDirectoryInExePath"] = null;
    }

    public void Dispose()
    {
        Environment.CurrentDirectory = _oldDirectory;
        _environment.Dispose();
        _docker.Dispose();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task RunAsync_AnotherDockerInTheCurrentDirectory_StartsTheOneInPath()
    {
        // Arrange
        File.WriteAllText(FakeDocker.CommandName, "not the docker command");
        FakeDocker.InstallTo(_inPath);
        _environment["PATH"] = $".{Path.PathSeparator}{_inPath}";

        // Act
        await RunAsync();

        // Assert
        Assert.Single(_docker.Calls);
    }

    [Fact]
    public async Task RunAsync_DockerOnlyInTheCurrentDirectory_ThrowsAndTellsWhatNeedsIt()
    {
        // Arrange
        FakeDocker.InstallTo(Environment.CurrentDirectory);
        _environment["PATH"] = $".{Path.PathSeparator}{_inPath}";

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(RunAsync);

        // Assert
        Assert.Equal("Docker failed to pull image 'redis': the 'docker' command is not in PATH.", exception.Message);
        Assert.Empty(_docker.Calls);
    }

    [Fact(Skip = "Elsewhere a quote is a part of the name.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task RunAsync_DirectoryInQuotes_IsStillInPath()
    {
        // Arrange
        FakeDocker.InstallTo(_inPath);
        _environment["PATH"] = $"\"{_inPath}\"";

        // Act
        await RunAsync();

        // Assert
        Assert.Single(_docker.Calls);
    }

    [Fact(Skip = "Windows has no file modes.", SkipType = typeof(Platform), SkipWhen = nameof(Platform.IsWindows))]
    public async Task RunAsync_FileThatNobodyMayExecute_StartsTheNextOneInPath()
    {
        // Arrange
        var first = _root.CreateSubdirectory("first").FullName;
        File.WriteAllText(Path.Combine(first, FakeDocker.CommandName), "not a program");
        FakeDocker.InstallTo(_inPath);
        _environment["PATH"] = $"{first}{Path.PathSeparator}{_inPath}";

        // Act
        await RunAsync();

        // Assert
        Assert.Single(_docker.Calls);
    }

    // It breaks File.GetUnixFileMode, although the file exists.
    [Fact(Skip = "Windows has no file modes.", SkipType = typeof(Platform), SkipWhen = nameof(Platform.IsWindows))]
    public async Task RunAsync_LinkToAMissingFile_StartsTheNextOneInPath()
    {
        // Arrange
        var first = _root.CreateSubdirectory("first").FullName;
        File.CreateSymbolicLink(Path.Combine(first, FakeDocker.CommandName), Path.Combine(first, "missing"));
        FakeDocker.InstallTo(_inPath);
        _environment["PATH"] = $"{first}{Path.PathSeparator}{_inPath}";

        // Act
        await RunAsync();

        // Assert
        Assert.Single(_docker.Calls);
    }

    // With its address alone the builder that the user chose for the context would not be used.
    [Fact]
    public async Task PullImageAsync_ConnectedToAContext_CommandGetsItsName()
    {
        // Arrange
        using var contexts = new ContextDirectory();
        await using var server = EngineServer.Start("tcp");
        contexts.Write("build-server", server.Address.OriginalString);
        FakeDocker.InstallTo(_inPath);
        _environment["PATH"] = _inPath;
        _environment["DOCKER_CONFIG"] = contexts.FullPath;
        _environment["DOCKER_HOST"] = null;
        _environment["DOCKER_CONTEXT"] = "build-server";
        await using var engine = await DockerEngine.ConnectAsync();

        // Act
        await engine.PullImageAsync(_docker.DirectoryPath);

        // Assert
        Assert.Equal("build-server", Assert.Single(_docker.Calls).Environment["DOCKER_CONTEXT"]);
    }

    private Task RunAsync() => new DockerCli(new DockerEngineOptions(), FakeDocker.Endpoint).RunAsync(
        "pull image 'redis'", ["pull", _docker.DirectoryPath], ReadOnlyDictionary<string, string>.Empty, CancellationToken.None);
}
