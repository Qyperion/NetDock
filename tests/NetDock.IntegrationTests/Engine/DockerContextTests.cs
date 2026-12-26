using NetDock.Engine;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Engine;

/// <summary>Compares the address with that of the <c>docker</c> command, mostly for contexts that the command wrote into a
/// configuration directory of the test.</summary>
public sealed class DockerContextTests(EngineFixture docker) : IDisposable
{
    private readonly string _configuration = Directory.CreateTempSubdirectory("docker-config-").FullName;

    [Fact]
    public async Task Resolve_SettingsOfThisProcess_GivesTheAddressOfTheDockerCommand()
    {
        // Arrange
        _ = docker.Engine;

        // Act
        var endpoint = EngineEndpointResolver.ForThisProcess.Resolve(new DockerEngineOptions());

        // Assert
        Assert.Equal(await DockerCommand.RunAsync("context", "inspect", "--format", "{{.Endpoints.docker.Host}}"), endpoint.Address.OriginalString);
    }

    [Fact]
    public async Task Resolve_ContextsOfTheDockerCommand_GivesTheirAddresses()
    {
        // Arrange
        _ = docker.Engine;
        await RunAsync("context", "create", "build-server", "--docker", "host=tcp://build-server:2375");
        await RunAsync("context", "create", "test_1.local+x", "--docker", "host=tcp://127.0.0.1:2375");
        await RunAsync("context", "use", "test_1.local+x");

        // Act
        string[] addresses = [Resolve().Address.OriginalString, Resolve("build-server").Address.OriginalString];

        // Assert
        Assert.Equal(
            [
                await RunAsync("context", "inspect", "--format", "{{.Endpoints.docker.Host}}"),
                await RunAsync("context", "inspect", "--format", "{{.Endpoints.docker.Host}}", "build-server"),
            ],
            addresses);
    }

    [Theory]
    [InlineData("ca={0}", true)]
    [InlineData("skip-tls-verify=true", false)]
    [InlineData("ca={0},skip-tls-verify=true", false)]
    public async Task Resolve_ContextWithTls_FindsTheCertificatesWhereTheDockerCommandKeepsThem(string options, bool isVerified)
    {
        // Arrange
        await using var proxy = new TlsProxy(docker.Engine);
        var authority = Path.Combine(proxy.CertificateDirectory, "ca.pem");
        await RunAsync("context", "create", "secure", "--docker", $"host=tcp://build-server:2376,{string.Format(options, authority)}");

        // Act
        var endpoint = Resolve("secure");

        // Assert
        var certificates = await RunAsync("context", "inspect", "--format", "{{.Storage.TLSPath}}", "secure");
        Assert.Equal(new EngineTls(Path.Combine(certificates, "docker"), isVerified), endpoint.Tls);
    }

    public void Dispose() => Directory.Delete(_configuration, recursive: true);

    private EngineEndpoint Resolve(string? context = null)
    {
        var variables = new Dictionary<string, string?> { ["DOCKER_CONFIG"] = _configuration, ["DOCKER_CONTEXT"] = context };
        return new EngineEndpointResolver(variables.GetValueOrDefault, homeDirectory: "").Resolve(new DockerEngineOptions());
    }

    private Task<string> RunAsync(params string[] arguments) => DockerCommand.RunAsync(["--config", _configuration, .. arguments]);
}
