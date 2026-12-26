// snippet: GettingStarted.Fixture
using NetDock;
using NetDock.Containers;
using NetDock.Testing;
// endsnippet

namespace Documentation.Examples;

// snippet: GettingStarted.Fixture
public sealed class RedisFixture : DockerFixture, IAsyncLifetime
{
    public string Address { get; private set; } = "";

    protected override async Task StartAsync(DockerEngine docker)
    {
        var redis = Own(await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Ports = [new PortBinding(6379)],
        }));

        await redis.StartAsync();
        await redis.WaitForLogAsync("Ready to accept connections");
        var endpoint = await redis.GetHostEndpointAsync(6379);
        Address = endpoint.ToString();
    }
}
// endsnippet
