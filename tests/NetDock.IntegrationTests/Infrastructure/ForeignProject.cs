namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>A Compose project that somebody starts with the <c>docker</c> command.</summary>
internal sealed class ForeignProject(string file) : IAsyncDisposable
{
    public string Name { get; } = TestRun.UniqueName("project");

    /// <summary>What Docker has of a project, whoever started it.</summary>
    /// <returns>The names of its containers, networks, named volumes and images in the order of the alphabet.</returns>
    public static async Task<string[]> FindPartsAsync(string project)
    {
        string[] filter = ["--filter", $"label=com.docker.compose.project={project}"];
        var lists = await Task.WhenAll(
            DockerCommand.RunAsync(["ps", "--all", .. filter, "--format", "{{.Names}}"]),
            DockerCommand.RunAsync(["network", "ls", .. filter, "--format", "{{.Name}}"]),
            DockerCommand.RunAsync(["volume", "ls", .. filter, "--format", "{{.Name}}"]),
            DockerCommand.RunAsync(["image", "ls", .. filter, "--format", "{{.Repository}}"]));
        return [.. lists.SelectMany(l => l.Split('\n', StringSplitOptions.RemoveEmptyEntries)).Order(StringComparer.Ordinal)];
    }

    public Task StartAsync() => RunAsync("up", "--detach");

    /// <summary>Removes the containers and the networks. The volumes stay.</summary>
    public Task DownAsync(params string[] options) => RunAsync(["down", "--timeout", "0", .. options]);

    public async ValueTask DisposeAsync() => await DownAsync("--volumes");

    private Task RunAsync(params string[] command) => DockerCommand.RunAsync(["compose", "--project-name", Name, "--file", file, .. command]);
}
