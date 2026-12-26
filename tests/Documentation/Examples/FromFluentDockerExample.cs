using NetDock;
using NetDock.Containers;

namespace Documentation.Examples;

internal static class FromFluentDockerExample
{
    internal static async Task RunAsync()
    {
        // snippet: FromFluentDocker
        await using var docker = await DockerEngine.ConnectAsync();
        await using var postgres = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "postgres:17-alpine",
            Environment = { ["POSTGRES_PASSWORD"] = "secret" },
            Ports = [new PortBinding(5432)],
        });

        await postgres.StartAsync();
        await postgres.WaitForCommandAsync(["pg_isready", "--host", "localhost"]);
        var endpoint = await postgres.GetHostEndpointAsync(5432);
        // endsnippet
    }
}
