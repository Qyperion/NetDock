using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Engine;

/// <summary>What the library takes from this process and what it leaves alone.</summary>
[Collection<ProcessStateCollection>]
public sealed class ProcessStateTests : IDisposable
{
    private readonly EnvironmentVariables _environment = new();
    private readonly FakeWebServer _proxy = new("502 Bad Gateway");
    private readonly IWebProxy _systemProxy = HttpClient.DefaultProxy;

    public void Dispose()
    {
        HttpClient.DefaultProxy = _systemProxy;
        _proxy.Dispose();
        _environment.Dispose();
    }

    [Fact]
    public async Task ConnectAsync_DockerHostOfThisProcess_IsTheAddress()
    {
        // Arrange
        await using var server = EngineServer.Start("tcp");
        _environment["DOCKER_HOST"] = server.Address.OriginalString;

        // Act
        await using var engine = await DockerEngine.ConnectAsync();

        // Assert
        Assert.Equal(["GET /version"], server.Requests);
    }

    [Fact]
    public async Task ConnectAsync_SystemHasAProxy_GoesPastIt()
    {
        // Arrange
        await using var server = EngineServer.Start("tcp");
        HttpClient.DefaultProxy = new WebProxy(FakeContainer.Host, _proxy.Port);

        // Act
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = server.Address });

        // Assert
        Assert.Empty(_proxy.Requests);
        Assert.Equal(["GET /version"], server.Requests);
    }

    [Fact]
    public async Task WaitForHttpAsync_SystemHasAProxy_GoesPastIt()
    {
        // Arrange
        using var server = new FakeWebServer("200 OK");
        var fake = new FakeContainer { HostPort = server.Port };
        HttpClient.DefaultProxy = new WebProxy(FakeContainer.Host, _proxy.Port);

        // Act
        await fake.Container.WaitForHttpAsync(80, isReady: _ => true).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Empty(_proxy.Requests);
        Assert.Single(server.Requests);
    }
}
