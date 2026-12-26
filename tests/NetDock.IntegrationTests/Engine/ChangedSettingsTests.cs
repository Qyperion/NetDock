using NetDock.Images;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Engine;

/// <summary>Builds and pulls go where the connection goes, although the <c>docker</c> command that does them reads its settings
/// anew every time.</summary>
[Collection<ProcessStateCollection>]
public sealed class ChangedSettingsTests(EngineFixture docker) : IDisposable
{
    private const string Nowhere = "tcp://127.0.0.1:1";

    private readonly EnvironmentVariables _environment = new();
    private readonly string _configuration = AddPlugins(Directory.CreateTempSubdirectory("docker-config-").FullName);

    [Theory]
    [InlineData("the current context")]
    [InlineData("DOCKER_CONTEXT")]
    [InlineData("DOCKER_HOST")]
    [InlineData("the defaults")]
    public async Task ConnectAsync_SettingsChangeAfterwards_BuildsAndPullsStayWithTheEngine(string setting)
    {
        // Arrange
        var address = docker.Engine.Endpoint.Address.OriginalString;
        SetVariables(host: null, context: null);
        await DockerCommand.RunAsync("context", "create", "engine", "--docker", $"host={address}");
        await DockerCommand.RunAsync("context", "create", "nowhere", "--docker", $"host={Nowhere}");
        if (setting == "the current context")
            await DockerCommand.RunAsync("context", "use", "engine");

        SetVariables(setting == "DOCKER_HOST" ? address : null, setting == "DOCKER_CONTEXT" ? "engine" : null);
        await using var engine = await DockerEngine.ConnectAsync();

        // Act
        SetVariables(host: null, context: null);
        await DockerCommand.RunAsync("context", "use", "nowhere");
        SetVariables(Nowhere, "nowhere");

        // Assert
        await AssertBuildsAndPullsReachItAsync(engine);
    }

    [Theory]
    [InlineData("DOCKER_CONTEXT")]
    [InlineData("DOCKER_HOST")]
    public async Task ConnectAsync_SettingsWithTlsChangeAfterwards_BuildsAndPullsKeepTheCertificates(string setting)
    {
        // Arrange
        await using var proxy = new TlsProxy(docker.Engine);
        SetVariables(host: null, context: null);
        await DockerCommand.RunAsync("context", "create", "engine", "--docker", proxy.ContextOptions);
        if (setting == "DOCKER_HOST")
            SetVariables(proxy.Address, context: null, proxy.CertificateDirectory);
        else
            SetVariables(host: null, "engine");

        await using var engine = await DockerEngine.ConnectAsync();

        // Act: this directory has no certificates.
        SetVariables(Nowhere, "nowhere", _configuration);

        // Assert
        await AssertBuildsAndPullsReachItAsync(engine);
    }

    [Theory]
    [InlineData("its address")]
    [InlineData("the directory with it")]
    public async Task ConnectAsync_ContextChangesAfterwards_BuildsAndPullsStayWithTheEngine(string change)
    {
        // Arrange
        SetVariables(host: null, context: null);
        await DockerCommand.RunAsync("context", "create", "engine", "--docker", $"host={docker.Engine.Endpoint.Address.OriginalString}");
        SetVariables(host: null, "engine");
        await using var engine = await DockerEngine.ConnectAsync();

        // Act
        if (change == "its address")
            await DockerCommand.RunAsync("context", "update", "engine", "--docker", $"host={Nowhere}");
        else
            _environment["DOCKER_CONFIG"] = AddPlugins(Directory.CreateDirectory(Path.Combine(_configuration, "other")).FullName);

        // Assert
        await AssertBuildsAndPullsReachItAsync(engine);
    }

    public void Dispose()
    {
        _environment.Dispose();
        Directory.Delete(_configuration, recursive: true);
    }

    // The plugins of the docker command can be only in the configuration of the user, as on macOS. Windows allows a link only with
    // special rights, but there they are also in a directory of the system.
    private static string AddPlugins(string configuration)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var plugins = Path.Combine(home, ".docker", "cli-plugins");
        if (!OperatingSystem.IsWindows() && Directory.Exists(plugins))
            Directory.CreateSymbolicLink(Path.Combine(configuration, "cli-plugins"), plugins);

        return configuration;
    }

    private async Task AssertBuildsAndPullsReachItAsync(DockerEngine engine)
    {
        using var context = new BuildContext { ["Dockerfile"] = BuildContext.FromScratch };
        var options = new ImageBuildOptions { Tag = TestRun.UniqueName("image"), ContextPath = context.DirectoryPath };
        var image = await engine.BuildImageAsync(options);
        var refusal = await Assert.ThrowsAsync<DockerException>(() => engine.PullImageAsync("127.0.0.1:9/none"));

        SetVariables(engine.Endpoint.Address.OriginalString, context: null, engine.Endpoint.Tls?.CertificateDirectory);
        Assert.Equal(await DockerCommand.RunAsync("image", "inspect", "--format", "{{.Id}}", options.Tag), image.Id);
        // Only an engine that got the pull can refuse it.
        Assert.Contains("\nError response from daemon: ", refusal.Message, StringComparison.Ordinal);
    }

    private void SetVariables(string? host, string? context, string? certificates = null)
    {
        _environment["DOCKER_CONFIG"] = _configuration;
        _environment["DOCKER_HOST"] = host;
        _environment["DOCKER_CONTEXT"] = context;
        _environment["DOCKER_TLS_VERIFY"] = certificates is null ? null : "1";
        _environment["DOCKER_CERT_PATH"] = certificates;
    }
}
