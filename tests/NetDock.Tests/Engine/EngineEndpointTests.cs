using NetDock.Engine;

namespace NetDock.Tests.Engine;

public sealed class EngineEndpointTests
{
    [Theory]
    [InlineData("npipe:////./pipe/docker_engine", "localhost", "http://docker/")]
    [InlineData("unix:///var/run/docker.sock", "localhost", "http://docker/")]
    [InlineData("tcp://127.0.0.1:23750", "127.0.0.1", "http://127.0.0.1:23750/")]
    [InlineData("tcp://[::1]:2375", "[::1]", "http://[::1]:2375/")]
    [InlineData("tcp://0.0.0.0:2375", "127.0.0.1", "http://127.0.0.1:2375/")]
    [InlineData("tcp://[::]:2375", "[::1]", "http://[::1]:2375/")]
    [InlineData("tcp://gateway:80/docker", "gateway", "http://gateway/docker/")]
    public void HostAndHttpAddress_OfAnAddress_LeadToTheEngine(string address, string host, string httpAddress)
    {
        // Act
        var endpoint = new EngineEndpoint(new Uri(address), "a test");

        // Assert
        Assert.Equal(host, endpoint.Host);
        Assert.Equal(httpAddress, endpoint.HttpAddress.AbsoluteUri);
        Assert.Equal($"The address {address} comes from a test.", endpoint.ToString());
    }

    [Fact]
    public void HttpAddress_OfAnEngineWithTls_IsAnHttpsAddress()
    {
        // Act
        var endpoint = new EngineEndpoint(new Uri("tcp://0.0.0.0:2376/docker"), "a test") { Tls = new EngineTls("certificates") };

        // Assert
        Assert.Equal("https://127.0.0.1:2376/docker/", endpoint.HttpAddress.AbsoluteUri);
    }

    [Theory]
    [InlineData("npipe:////./pipe/docker_engine", true)]
    [InlineData("unix:///var/run/docker.sock", true)]
    [InlineData("tcp://localhost:2375", true)]
    [InlineData("tcp://LOCALHOST:2375", true)]
    [InlineData("tcp://127.0.0.2:2375", true)]
    [InlineData("tcp://[::1]:2375", true)]
    [InlineData("tcp://0.0.0.0:2375", true)]
    [InlineData("tcp://[::]:2375", true)]
    [InlineData("tcp://192.168.1.5:2375", false)]
    [InlineData("tcp://build-server:2375", false)]
    [InlineData("tcp://127.example:2375", false)]
    public void IsOnThisMachine_OfAnAddress_CountsEveryAddressThatLeadsBack(string address, bool expected)
    {
        // Act
        var endpoint = new EngineEndpoint(new Uri(address), "a test");

        // Assert
        Assert.Equal(expected, endpoint.IsOnThisMachine);
    }
}
