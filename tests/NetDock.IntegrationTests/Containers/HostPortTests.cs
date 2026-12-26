using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

using System.Net;
using System.Net.Sockets;

namespace NetDock.IntegrationTests.Containers;

public sealed class HostPortTests(EngineFixture docker)
{
    // Without IPv6 a port on all addresses is open only for IPv4.
    [Theory]
    [InlineData(null, "localhost", "127.0.0.1")]
    [InlineData("0.0.0.0", "127.0.0.1")]
    [InlineData("::", "[::1]")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("::1", "[::1]")]
    public async Task GetHostEndpointAsync_AddressOfThePort_LeadsToTheContainer(string? address, params string[] hosts)
    {
        // Arrange
        var engine = docker.Engine;
        Assert.SkipWhen(engine.IsDockerDesktop && !Platform.IsWindows, "If this is a container, Docker Desktop opens the ports on another machine.");
        Assert.SkipWhen(
            OperatingSystem.IsMacOS() && address?.Contains(':') == true, "Lima passes on the ports of its virtual machine only for IPv4.");
        var hostAddress = address is null ? null : IPAddress.Parse(address);
        var server = TinyWebServer.Options;
        // For UDP, nc answers only the first port that sends something. Docker Desktop can send from another one after a pause.
        const string echo = "while true; do timeout 2 nc -l -u -p 53 -e cat; done";
        await using var container = await engine.CreateContainerAsync(server with
        {
            Command = ["sh", "-c", $"{echo} &\n{server.Command[^1]}"],
            Ports = [new PortBinding(80) { HostAddress = hostAddress }, new PortBinding(53) { HostAddress = hostAddress, Protocol = PortProtocol.Udp }],
        });
        await container.StartAsync();
        Assert.SkipWhen(
            address?.Contains(':') == true && await DockerCommand.RunAsync("port", container.Id) == "", "This engine opens no ports for IPv6.");
        await container.WaitForHttpAsync(80, TinyWebServer.PathOf(container));

        // Act
        var tcp = await container.GetHostEndpointAsync(80);
        var udp = await container.GetHostEndpointAsync(53, PortProtocol.Udp);

        // Assert
        Assert.Contains(tcp.Host, hosts);
        Assert.Contains(udp.Host, hosts);
        using var http = new HttpClient();
        using var answer = await http.GetAsync(new Uri($"http://{tcp}{TinyWebServer.PathOf(container)}"));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        // Docker counts the ports of every address on its own, so the numbers for UDP come again at once. Lima then opens the new port
        // before it has closed the old one, which fails, and never tries again.
        if (OperatingSystem.IsMacOS())
            return;

        using var client = new UdpClient(udp.Host.Trim('[', ']'), udp.Port);
        await Eventually.IsTrueAsync("the container sends back what it gets over UDP", () => IsEchoAsync(client));
    }

    [Fact]
    public async Task GetHostEndpointAsync_PortWithAnAddressOfItsOwn_IsWhereDockerSays()
    {
        // Arrange
        var options = TestContainer.Options("sleep", "600") with { Ports = [new PortBinding(80) { HostAddress = IPAddress.Loopback }] };
        await using var container = await docker.Engine.CreateContainerAsync(options);
        await container.StartAsync();

        // Act
        var endpoint = await container.GetHostEndpointAsync(80);

        // Assert
        Assert.Equal(await DockerCommand.RunAsync("port", container.Id, "80/tcp"), endpoint.ToString());
    }

    [Fact]
    public async Task GetHostEndpointAsync_OnePortForBothProtocols_IsTheOneThatDockerNamesForEach()
    {
        // Arrange
        var options = TestContainer.Options("sleep", "600") with
        {
            Ports = [new PortBinding(53), new PortBinding(53) { Protocol = PortProtocol.Udp }],
        };
        await using var container = await docker.Engine.CreateContainerAsync(options);
        for (var start = 0; start < 2; start++)
        {
            await container.StartAsync();

            // Act
            var udp = (await container.GetHostEndpointAsync(53, PortProtocol.Udp)).Port;
            var tcp = (await container.GetHostEndpointAsync(53)).Port;

            // Assert
            Assert.StartsWith($"0.0.0.0:{udp}", await DockerCommand.RunAsync("port", container.Id, "53/udp"), StringComparison.Ordinal);
            Assert.StartsWith($"0.0.0.0:{tcp}", await DockerCommand.RunAsync("port", container.Id, "53/tcp"), StringComparison.Ordinal);
            await container.KillAsync();
        }
    }

    [Fact]
    public async Task GetHostEndpointAsync_InternalNetwork_SaysThatDockerOpensNoPort()
    {
        // Arrange
        var shared = docker.Engine;
        // Not as Docker Desktop, for which the method waits until the port can no longer open.
        var engine = new DockerEngine(shared.Client, shared.Cli, shared.Options, shared.Endpoint);
        await using var network = new NetworkName();
        await network.CreateAsync("--internal");
        await using var container = await DockerCommand.StartContainerAsync(
            engine, "--network", network.Value, "--publish", "80", "alpine", "sleep", "600");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.GetHostEndpointAsync(80));

        // Assert
        Assert.Equal(
            $"Container '{container.Name}' is Running and publishes 80/tcp, but Docker has opened no host port for it. "
            + "An internal network opens none, and neither does Docker Desktop when another container has the port.",
            exception.Message);
    }

    [Fact]
    public async Task GetHostEndpointAsync_AllExposedPortsArePublished_NamesThem()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(
            docker.Engine, "--publish-all", "--expose", "80", "--expose", "53/udp", "alpine");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.GetHostEndpointAsync(81));

        // Assert
        Assert.Equal(
            $"Container '{container.Name}' is Created and has no host port for 81/tcp. It publishes 53/udp, 80/tcp.", exception.Message);
    }

    private static async Task<bool> IsEchoAsync(UdpClient client)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        byte[] sent = [1, 2, 3];
        try
        {
            await client.SendAsync(sent);
            return (await client.ReceiveAsync(limit.Token)).Buffer.SequenceEqual(sent);
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException)
        {
            // The program may not listen yet, and UDP does not repeat what is lost.
            return false;
        }
    }
}
