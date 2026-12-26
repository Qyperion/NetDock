using NetDock.Tests.Fakes;

using System.Collections.Concurrent;

namespace NetDock.Tests.Engine;

public sealed class DockerEngineTests
{
    public static TheoryData<string, DockerEngineOptions> Impossible => new()
    {
        { "Endpoint", new() { Endpoint = new Uri("docker.sock", UriKind.Relative) } },
        { "Endpoint", new() { Endpoint = new Uri("tcp://") } },
        { "RequestTimeout", new() { RequestTimeout = TimeSpan.Zero } },
        { "RequestTimeout", new() { RequestTimeout = TimeSpan.FromDays(49) + TimeSpan.FromTicks(1) } },
        { "ReadinessTimeout", new() { ReadinessTimeout = TimeSpan.FromSeconds(-1) } },
        { "ReadinessTimeout", new() { ReadinessTimeout = TimeSpan.MaxValue } },
        { "HttpAttemptTimeout", new() { HttpAttemptTimeout = TimeSpan.Zero } },
    };

    [Theory]
    [MemberData(nameof(Impossible))]
    public async Task ConnectAsync_OptionThatCanNeverWork_ThrowsWithItsName(string name, DockerEngineOptions options)
    {
        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => DockerEngine.ConnectAsync(options));

        // Assert
        Assert.StartsWith($"DockerEngineOptions.{name} has to be ", exception.Message, StringComparison.Ordinal);
    }

    // The settings of Docker have a directory of their own, and a pipe or a socket needs none.
    [Theory]
    [InlineData(null)]
    [InlineData("npipe:////./pipe/docker_engine")]
    [InlineData("unix:///var/run/docker.sock")]
    [InlineData("https://build-server:2376")]
    public async Task ConnectAsync_CertificatesWithoutATcpAddress_Throws(string? endpoint)
    {
        // Arrange
        var options = new DockerEngineOptions { Endpoint = endpoint is null ? null : new Uri(endpoint), CertificateDirectory = "certificates" };

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => DockerEngine.ConnectAsync(options));

        // Assert
        Assert.StartsWith(
            "DockerEngineOptions.CertificateDirectory needs a tcp address in DockerEngineOptions.Endpoint.",
            exception.Message,
            StringComparison.Ordinal);
    }

    // For example from a variable that is not set on this machine.
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ConnectAsync_EmptyCertificateDirectory_Throws(string empty)
    {
        // Arrange
        var options = new DockerEngineOptions { Endpoint = new Uri("tcp://build-server"), CertificateDirectory = empty };

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => DockerEngine.ConnectAsync(options));

        // Assert
        Assert.StartsWith("DockerEngineOptions.CertificateDirectory is empty.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DockerEngineOptions_Defaults_AreTheTimesOfTheDocumentation()
    {
        // Act
        var options = new DockerEngineOptions();

        // Assert
        Assert.Equal(TimeSpan.FromMinutes(2), options.RequestTimeout);
        Assert.Equal(TimeSpan.FromMinutes(1), options.ReadinessTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), options.HttpAttemptTimeout);
    }

    [Fact]
    public async Task ConnectAsync_NoTimeLimits_Connects()
    {
        // Arrange
        await using var server = EngineServer.Start("tcp");
        var options = new DockerEngineOptions
        {
            Endpoint = server.Address,
            RequestTimeout = Timeout.InfiniteTimeSpan,
            ReadinessTimeout = Timeout.InfiniteTimeSpan,
            HttpAttemptTimeout = Timeout.InfiniteTimeSpan,
        };

        // Act
        await using var engine = await DockerEngine.ConnectAsync(options);

        // Assert
        Assert.Equal(["GET /version"], server.Requests);
    }

    [Theory]
    [InlineData("Docker Desktop 4.103.0 (210443)", true)]
    [InlineData("Docker Engine - Community", false)]
    public async Task ConnectAsync_Platform_TellsWhetherItIsDockerDesktop(string platform, bool isDockerDesktop)
    {
        // Arrange
        await using var server = EngineServer.Start("tcp", async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.AnswerAsync($$$"""{"Version":"29.1.3","ApiVersion":"1.52","Platform":{"Name":"{{{platform}}}"}}""");
        });

        // Act
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = server.Address });

        // Assert
        Assert.Equal(isDockerDesktop, engine.IsDockerDesktop);
    }

    [Theory]
    [InlineData("23.0.6", "1.42", false)]
    [InlineData("24.0.9", "1.43", true)]
    [InlineData("29.1.3", "1.52", true)]
    public async Task ConnectAsync_Version_TellsWhetherAStartClearsOutOfMemory(string version, string apiVersion, bool clearsOutOfMemory)
    {
        // Arrange
        await using var server = EngineServer.Start("tcp", async connection =>
        {
            await connection.ReadRequestAsync();
            await connection.AnswerAsync($$"""{"Version":"{{version}}","ApiVersion":"{{apiVersion}}"}""");
        });

        // Act
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = server.Address });

        // Assert
        Assert.Equal(clearsOutOfMemory, engine.ClearsOutOfMemory);
    }

    [Fact]
    public async Task ConnectAsync_Log_GetsOneLineForItsRequest()
    {
        // Arrange
        var log = new ConcurrentQueue<string>();
        await using var server = EngineServer.Start("tcp");

        // Act
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = server.Address, Log = log.Enqueue });

        // Assert
        Assert.Matches(@"^GET version: 200 \(\d+ ms\)$", Assert.Single(log));
    }

    [Fact]
    public async Task CleanUpAsync_ExceptionThatIsNoDockerException_IsWrapped()
    {
        // Arrange
        var failures = new List<DockerException>();
        await using var engine = new FakeEngineHandler().CreateEngine(new DockerEngineOptions { CleanupFailed = failures.Add });
        var cause = new InvalidOperationException("Something else broke.");

        // Act
        await engine.CleanUpAsync(_ => throw cause);

        // Assert
        var failure = Assert.Single(failures);
        Assert.Equal("Something else broke.", failure.Message);
        Assert.Same(cause, failure.InnerException);
    }
}
