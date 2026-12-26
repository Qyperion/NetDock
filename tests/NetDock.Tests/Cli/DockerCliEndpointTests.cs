using NetDock.Engine;
using NetDock.Tests.Fakes;

using System.Collections.ObjectModel;

namespace NetDock.Tests.Cli;

[Collection<ProcessStateCollection>]
public sealed class DockerCliEndpointTests : IDisposable
{
    private const string Other = "of another engine";
    private const string Address = "tcp://127.0.0.1:2375";
    private const string Context = "desktop-linux";

    private static readonly string[] Variables =
        ["DOCKER_HOST", "DOCKER_CONTEXT", "DOCKER_TLS", "DOCKER_TLS_VERIFY", "DOCKER_CERT_PATH", "BUILDX_BUILDER"];

    private readonly FakeDocker _docker = new();
    private readonly EnvironmentVariables _environment = new();
    private readonly ContextDirectory _contexts = new();

    public DockerCliEndpointTests()
    {
        foreach (var name in Variables)
            _environment[name] = Other;

        _environment["DOCKER_CONFIG"] = _contexts.FullPath;
        _contexts.Write(Context, Address);
    }

    public void Dispose()
    {
        _environment.Dispose();
        _contexts.Dispose();
        _docker.Dispose();
    }

    // As if the variables had changed since the connection was made. A builder may belong to a context, so it stays.
    [Theory]
    [InlineData("DOCKER_CONTEXT", Context)]
    [InlineData("DOCKER_HOST", " 127.0.0.1:2375")]
    public async Task RunAsync_EndpointOfASetting_ComesFromTheSameSettingAgain(string variable, string value)
    {
        // Act
        var variables = await RunAsync(new EngineEndpoint(new Uri(Address), "a setting", [(variable, value)]));

        // Assert
        Assert.Equal(Expected(Other, (variable, value)), variables);
    }

    [Theory]
    [InlineData("DOCKER_HOST", "tcp://build-server:2376", "DOCKER_TLS_VERIFY")]
    [InlineData("DOCKER_HOST", "tcp://build-server:2376", "DOCKER_TLS")]
    [InlineData("DOCKER_CONTEXT", "default", "DOCKER_TLS_VERIFY")]
    public async Task RunAsync_SettingWithTls_BringsItsCertificatesAgain(string variable, string value, string tls)
    {
        // Arrange
        File.WriteAllText(Path.Combine(_contexts.FullPath, "ca.pem"), "authority");
        (string, string)[] settings = [(variable, value), (tls, "1"), ("DOCKER_CERT_PATH", _contexts.FullPath)];
        var endpoint = Resolve(settings);

        // Act
        var variables = await RunAsync(endpoint);

        // Assert
        Assert.Equal(Expected(Other, settings), variables);
    }

    // docker build would also look for the certificates of the variables.
    [Fact]
    public async Task RunAsync_ContextWithTls_IsTheOnlyVariable()
    {
        // Arrange
        _contexts.Write(Context, Address, usesTls: true);
        var endpoint = Resolve(("DOCKER_CONTEXT", Context));

        // Act
        var variables = await RunAsync(endpoint);

        // Assert
        Assert.NotNull(endpoint.Tls);
        Assert.Equal(Expected(Other, ("DOCKER_CONTEXT", Context)), variables);
    }

    // It is in no configuration directory.
    [Fact]
    public async Task RunAsync_DefaultContext_StaysTheDefaultContext()
    {
        // Arrange
        _contexts.Delete();
        var address = OperatingSystem.IsWindows() ? "npipe:////./pipe/docker_engine" : "unix:///var/run/docker.sock";

        // Act
        var variables = await RunAsync(new EngineEndpoint(new Uri(address), "the defaults", [("DOCKER_CONTEXT", "default")]));

        // Assert
        Assert.Equal(Expected(Other, ("DOCKER_CONTEXT", "default")), variables);
    }

    // The builder of such a context would build in another engine.
    [Theory]
    [InlineData("tcp://127.0.0.1:2376", false)]
    [InlineData(Address, true)]
    public async Task RunAsync_ContextHasChanged_KeepsTheAddress(string address, bool usesTls)
    {
        // Arrange
        _contexts.Write(Context, address, usesTls);

        // Act
        var variables = await RunAsync(new EngineEndpoint(new Uri(Address), "a setting", [("DOCKER_CONTEXT", Context)]));

        // Assert
        Assert.Equal(Expected(builder: null, ("DOCKER_HOST", Address)), variables);
    }

    [Theory]
    [InlineData("tcp://127.0.0.1:2376", true)]
    [InlineData(Address, false)]
    public async Task RunAsync_ContextWithTlsHasChanged_KeepsTheAddressAndTheCertificates(string address, bool usesTls)
    {
        // Arrange
        _contexts.Write(Context, Address, usesTls: true);
        var endpoint = Resolve(("DOCKER_CONTEXT", Context));
        _contexts.Write(Context, address, usesTls);

        // Act
        var variables = await RunAsync(endpoint);

        // Assert
        Assert.Equal(
            Expected(builder: null, ("DOCKER_HOST", Address), ("DOCKER_TLS_VERIFY", "1"), ("DOCKER_CERT_PATH", endpoint.Tls!.CertificateDirectory)),
            variables);
    }

    [Fact]
    public async Task RunAsync_ContextIsNotInTheConfigurationOfTheCommand_KeepsTheAddress()
    {
        // Arrange: a secret argument is a variable of the command, too.
        using var empty = new ContextDirectory();
        var secrets = new Dictionary<string, string> { ["DOCKER_CONFIG"] = empty.FullPath };

        // Act
        var variables = await RunAsync(new EngineEndpoint(new Uri(Address), "a setting", [("DOCKER_CONTEXT", Context)]), secrets);

        // Assert
        Assert.Equal(Expected(builder: null, ("DOCKER_HOST", Address)), variables);
    }

    // The command knows only the first form of a pipe address and does not decode a path.
    [Theory]
    [InlineData("npipe:////./pipe/docker_engine", "npipe:////./pipe/docker_engine")]
    [InlineData("npipe://./pipe/docker_engine", "npipe:////./pipe/docker_engine")]
    [InlineData("npipe://localhost/pipe/docker_engine", "npipe:////./pipe/docker_engine")]
    [InlineData("npipe:///pipe/docker_engine", "npipe:////./pipe/docker_engine")]
    [InlineData("npipe://./docker_engine", "npipe:////./pipe/docker_engine")]
    [InlineData("npipe:////./pipe/my%20engine", "npipe:////./pipe/my engine")]
    [InlineData("unix:///var/run/docker.sock", "unix:///var/run/docker.sock")]
    [InlineData("unix:///home/my%20user/docker.sock", "unix:///home/my user/docker.sock")]
    [InlineData("tcp://127.0.0.1:2375", "tcp://127.0.0.1:2375")]
    [InlineData("tcp://build-server:2375/docker/", "tcp://build-server:2375/docker")]
    // The library itself connects to this machine there, and with TLS the command would look for 0.0.0.0 in the certificate.
    [InlineData("tcp://0.0.0.0:2376", "tcp://127.0.0.1:2376")]
    [InlineData("tcp://[::]:2376", "tcp://[::1]:2376")]
    public async Task RunAsync_GivenEndpoint_IsTheOnlyChoice(string endpoint, string host)
    {
        // Act
        var variables = await RunAsync(new EngineEndpoint(new Uri(endpoint), "an option"));

        // Assert
        Assert.Equal(Expected(builder: null, ("DOCKER_HOST", host)), variables);
    }

    [Theory]
    [InlineData(true, "DOCKER_TLS_VERIFY")]
    [InlineData(false, "DOCKER_TLS")]
    public async Task RunAsync_GivenEndpointWithTls_BringsItsCertificates(bool isVerified, string variable)
    {
        // Act
        var variables = await RunAsync(new EngineEndpoint(new Uri(Address), "an option") { Tls = new EngineTls("/certificates", isVerified) });

        // Assert
        Assert.Equal(Expected(builder: null, ("DOCKER_HOST", Address), (variable, "1"), ("DOCKER_CERT_PATH", "/certificates")), variables);
    }

    // Compose 2.37 and 2.38 build with Bake, unless this forbids it, and then nobody finds the images of a project again.
    [Theory]
    [InlineData(null, "false")]
    [InlineData("true", "true")]
    public async Task RunAsync_BuilderOfCompose_IsTheOneThatMarksItsImagesUnlessTheUserHasChosen(string? chosen, string expected)
    {
        // Arrange
        _environment["COMPOSE_BAKE"] = chosen;

        // Act
        await using var cli = _docker.CreateCli();
        await cli.RunAsync("start", [_docker.DirectoryPath], new Dictionary<string, string>(), CancellationToken.None);

        // Assert
        Assert.Equal(expected, Assert.Single(_docker.Calls).Environment["COMPOSE_BAKE"]);
    }

    // With colors Compose refuses the option --progress plain, which it gets from the library.
    [Theory]
    [InlineData(null, "never")]
    [InlineData("auto", "auto")]
    public async Task RunAsync_ColorsOfCompose_AreOffUnlessTheCallerWantsThem(string? chosen, string expected)
    {
        // Arrange
        _environment["COMPOSE_ANSI"] = "always";
        var none = new Dictionary<string, string>();

        // Act
        await using var cli = _docker.CreateCli();
        await cli.RunAsync(
            "start",
            [_docker.DirectoryPath],
            none,
            CancellationToken.None,
            variables: chosen is null ? none : new Dictionary<string, string> { ["COMPOSE_ANSI"] = chosen });

        // Assert
        Assert.Equal(expected, Assert.Single(_docker.Calls).Environment["COMPOSE_ANSI"]);
    }

    // Compose looks for the exact name first and would find that of a file .env.
    [Theory(Skip = "Elsewhere these are two variables.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_VariableIsHereInAnotherCase_GetsTheNameOfTheCaller(bool isSecret)
    {
        // Arrange
        _environment["NetDock_Tag"] = "of this process";
        var variables = new Dictionary<string, string> { ["NETDOCK_TAG"] = "nightly" };
        var none = new Dictionary<string, string>();

        // Act
        await using var cli = _docker.CreateCli();
        await cli.RunAsync(
            "start", [_docker.DirectoryPath], isSecret ? variables : none, CancellationToken.None, variables: isSecret ? none : variables);

        // Assert
        var environment = Assert.Single(_docker.Calls).Environment;
        Assert.Equal("nightly", environment["NETDOCK_TAG"]);
        Assert.DoesNotContain("NetDock_Tag", environment);
    }

    // The old builder does not know the options of a build.
    [Fact]
    public async Task RunAsync_BuildKitIsTurnedOffHere_TurnsItOn()
    {
        // Arrange
        _environment["DOCKER_BUILDKIT"] = "0";

        // Act
        await RunAsync(endpoint: null);

        // Assert
        Assert.Equal("1", Assert.Single(_docker.Calls).Environment["DOCKER_BUILDKIT"]);
    }

    // The command gets no other of the variables.
    private static Dictionary<string, string?> Expected(string? builder, params (string Name, string Value)[] variables) =>
        Variables.ToDictionary(v => v, v => v == "BUILDX_BUILDER" ? builder : variables.FirstOrDefault(s => s.Name == v).Value);

    private EngineEndpoint Resolve(params (string Name, string Value)[] settings) => EngineEndpointResolver
        .For(settings.Append(("DOCKER_CONFIG", _contexts.FullPath)).ToDictionary(s => s.Item1, s => (string?)s.Item2))
        .Resolve(new DockerEngineOptions());

    // Returns what the command got in place of the variables.
    private async Task<Dictionary<string, string?>> RunAsync(EngineEndpoint? endpoint, IDictionary<string, string>? secrets = null)
    {
        var cli = _docker.CreateCli(endpoint: endpoint);
        await cli.RunAsync("do it", [_docker.DirectoryPath], secrets ?? ReadOnlyDictionary<string, string>.Empty, CancellationToken.None);
        var environment = Assert.Single(_docker.Calls).Environment;
        return Variables.ToDictionary(v => v, v => environment.GetValueOrDefault(v));
    }
}
