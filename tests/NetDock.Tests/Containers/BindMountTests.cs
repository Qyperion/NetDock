using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.Tests.Containers;

public sealed class BindMountTests
{
    private const string Local = "npipe:////./pipe/docker_engine";
    private const string Remote = "tcp://docker.example:2375";

    private readonly FakeEngineHandler _handler =
        new FakeEngineHandler().Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1"}""");

    private static string Missing => Path.Combine(Environment.CurrentDirectory, "no such directory", "realm.json");

    [Fact]
    public async Task CreateContainerAsync_RelativeHostPath_StartsAtTheCurrentDirectory()
    {
        // Act
        var sources = await CreateAsync(Local, ".");

        // Assert
        Assert.Equal([Environment.CurrentDirectory], sources);
    }

    [Fact]
    public async Task CreateContainerAsync_ExistingFileAndDirectory_AreSent()
    {
        // Arrange
        var file = typeof(BindMountTests).Assembly.Location;
        var directory = Path.GetDirectoryName(file)!;

        // Act
        var sources = await CreateAsync(Local, file, directory);

        // Assert
        Assert.Equal([file, directory], sources);
    }

    [Theory(Skip = "Only Docker Desktop on Windows creates missing paths.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    [InlineData(Local, @"no such directory\realm.json")]
    [InlineData(Local, "./no such directory/realm.json")]
    [InlineData("tcp://127.0.0.2:2375", @"no such directory\realm.json")]
    public async Task CreateContainerAsync_MissingWindowsPathOnThisMachine_ThrowsAndSendsNothing(string address, string hostPath)
    {
        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => CreateAsync(address, ".", hostPath));

        // Assert
        Assert.StartsWith($"ContainerOptions.BindMounts has the HostPath '{Missing}', which does not exist.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_handler.Requests);
    }

    [Fact(Skip = "Engines on Linux refuse missing paths themselves.", SkipType = typeof(Platform), SkipWhen = nameof(Platform.IsWindows))]
    public async Task CreateContainerAsync_MissingLinuxPathOnThisMachine_IsLeftToTheEngine()
    {
        // Act
        var sources = await CreateAsync(Local, "no such directory/realm.json");

        // Assert
        Assert.Equal([Missing], sources);
    }

    [Fact]
    public async Task CreateContainerAsync_MissingPathForAnEngineElsewhere_IsLeftToTheEngine()
    {
        // Act
        var sources = await CreateAsync(Remote, Path.Combine("no such directory", "realm.json"));

        // Assert
        Assert.Equal([Missing], sources);
    }

    [Theory]
    [InlineData(Local)]
    [InlineData(Remote)]
    public async Task CreateContainerAsync_HostPathFromTheRoot_IsLeftToTheEngineAsItIs(string address)
    {
        // Act
        var sources = await CreateAsync(address, "/no such directory/docker.sock");

        // Assert
        Assert.Equal(["/no such directory/docker.sock"], sources);
    }

    // Returns the host paths that the engine received.
    private async Task<string?[]> CreateAsync(string address, params string[] hostPaths)
    {
        await using var engine = _handler.CreateEngine(address: address);
        await engine.CreateContainerAsync(new ContainerOptions
        {
            Image = "alpine",
            Name = "web",
            BindMounts = [.. hostPaths.Select(p => new BindMount(p, "/data"))],
        });
        var mounts = JsonNode.Parse(Assert.Single(_handler.Requests).Body!)!["HostConfig"]!["Mounts"]!.AsArray();
        return [.. mounts.Select(m => (string?)m!["Source"])];
    }
}
