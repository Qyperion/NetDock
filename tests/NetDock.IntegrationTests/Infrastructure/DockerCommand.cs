using NetDock.Containers;

using System.Diagnostics;
using System.Text;

namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>The official <c>docker</c> command. It shares no code with the library, so it can create what a test needs and
/// witness what the library did.</summary>
internal static class DockerCommand
{
    /// <summary>Creates a container of this run and leaves it stopped. Disposing it removes it.</summary>
    /// <param name="arguments">What follows the name in <c>docker create</c>: options, the image and its command.</param>
    public static async Task<DockerContainer> CreateContainerAsync(DockerEngine engine, params string[] arguments)
    {
        var name = TestRun.UniqueName("container");
        var id = await RunAsync(["create", "--name", name, "--label", TestRun.Label, .. arguments]);
        return new DockerContainer(engine, id, name, isCreator: true);
    }

    /// <summary>Creates a container of this run and starts it. Disposing it removes it.</summary>
    /// <param name="arguments">What follows the name in <c>docker create</c>: options, the image and its command.</param>
    public static async Task<DockerContainer> StartContainerAsync(DockerEngine engine, params string[] arguments)
    {
        var container = await CreateContainerAsync(engine, arguments);
        await container.StartAsync();
        return container;
    }

    /// <summary>Gives another name to an image, which is pulled first if it is missing.</summary>
    public static async Task TagAsync(string image, string name)
    {
        // "docker tag" does not pull, and "docker pull" asks the registry also for an image that is there.
        await RunAsync("rm", await RunAsync("create", "--label", TestRun.Label, image));
        await RunAsync("tag", image, name);
    }

    /// <summary>Runs the command and fails the test when it fails.</summary>
    /// <returns>The standard output without the last line break.</returns>
    public static async Task<string> RunAsync(params string[] arguments)
    {
        var (exitCode, output, error) = await TryRunAsync(arguments);
        Assert.True(exitCode == 0, $"'docker {string.Join(' ', arguments)}' ended with {exitCode}: {error}");
        return output.TrimEnd('\r', '\n');
    }

    /// <summary>Runs the command, which may fail.</summary>
    public static async Task<(int ExitCode, string Output, string Error)> TryRunAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo("docker", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // Compose 2.37 and 2.38 otherwise build images without the labels by which the tests find them.
        start.Environment.TryAdd("COMPOSE_BAKE", "false");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output, await error);
    }
}
