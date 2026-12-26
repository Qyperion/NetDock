using NetDock.Engine;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Engine;

/// <summary>Compares what the library and the <c>docker</c> command take from the variables for TLS.</summary>
[Collection<ProcessStateCollection>]
public sealed class TlsVariablesTests(EngineFixture docker) : IDisposable
{
    private readonly EnvironmentVariables _environment = new();

    public void Dispose() => _environment.Dispose();

    [Theory]
    [InlineData("DOCKER_TLS_VERIFY", null)]
    [InlineData("DOCKER_TLS", null)]
    [InlineData("DOCKER_TLS_VERIFY", "tcp://build-server")]
    [InlineData("DOCKER_TLS_VERIFY", "tcp://:2377")]
    public async Task Resolve_VariablesForTls_GivesTheAddressOfTheDockerCommand(string variable, string? host)
    {
        // Arrange
        await using var proxy = new TlsProxy(docker.Engine);
        _environment["DOCKER_HOST"] = host;
        _environment["DOCKER_CONTEXT"] = host is null ? "default" : null;
        _environment["DOCKER_TLS_VERIFY"] = null;
        _environment["DOCKER_TLS"] = null;
        _environment[variable] = "1";
        _environment["DOCKER_CERT_PATH"] = proxy.CertificateDirectory;

        // Act
        var endpoint = EngineEndpointResolver.ForThisProcess.Resolve(new DockerEngineOptions());

        // Assert
        var expected = await DockerCommand.RunAsync(
            "context", "inspect", "--format", "{{.Endpoints.docker.Host}} without verification: {{.Endpoints.docker.SkipTLSVerify}}");
        Assert.Equal(expected, $"{endpoint.Address.OriginalString} without verification: {(endpoint.Tls!.IsVerified ? "false" : "true")}");
    }
}
