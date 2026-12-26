using NetDock.Containers;

namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>Containers that the library creates for a test.</summary>
internal static class TestContainer
{
    /// <summary>Options with the label of this run, so that nothing stays behind when a test fails.</summary>
    public static ContainerOptions Options(params string[] command) =>
        new() { Image = "alpine", Command = command, Labels = { [TestRun.LabelName] = TestRun.Id } };

    /// <summary>Runs a container until it ends by itself.</summary>
    /// <returns>Its standard output without the last line break.</returns>
    public static async Task<string> RunAsync(DockerEngine engine, ContainerOptions options)
    {
        await using var container = await engine.CreateContainerAsync(options);
        await container.StartAsync();
        await DockerCommand.RunAsync("wait", container.Id);
        return await DockerCommand.RunAsync("logs", container.Id);
    }

    /// <summary>The name of the only volume of a container.</summary>
    public static Task<string> GetVolumeAsync(DockerContainer container) =>
        DockerCommand.RunAsync("inspect", "--format", "{{range .Mounts}}{{.Name}}{{end}}", container.Id);

    /// <summary>Which of these volumes exist.</summary>
    public static Task<string> FindVolumesAsync(params string[] names) =>
        DockerCommand.RunAsync(["volume", "ls", "--quiet", .. names.SelectMany(n => new[] { "--filter", $"name=^{n}$" })]);

    /// <summary>The full ids of the containers with this name, running or not.</summary>
    public static Task<string> FindByNameAsync(string name) =>
        DockerCommand.RunAsync("ps", "--all", "--quiet", "--no-trunc", "--filter", $"name=^/{name}$");
}
