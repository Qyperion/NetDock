// snippet: Readme
using NetDock;
using NetDock.Containers;
// endsnippet

namespace Documentation.Examples;

internal static class ReadmeExample
{
    internal static async Task RunAsync()
    {
        // snippet: Readme
        await using var docker = await DockerEngine.ConnectAsync();
        await using var redis = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Ports = [new PortBinding(6379)],
        });

        await redis.StartAsync();
        await redis.WaitForLogAsync("Ready to accept connections");

        var endpoint = await redis.GetHostEndpointAsync(6379);
        Console.WriteLine($"Redis listens on {endpoint}. Press Enter to remove it.");
        Console.ReadLine();
        // endsnippet
    }
}
