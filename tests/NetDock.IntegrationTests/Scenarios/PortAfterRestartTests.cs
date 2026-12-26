using NetDock.Cli;
using NetDock.Containers;
using NetDock.Engine;
using NetDock.IntegrationTests.Infrastructure;

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace NetDock.IntegrationTests.Scenarios;

public sealed class PortAfterRestartTests(EngineFixture docker)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartAsync_EngineStillNamesThePortOfTheRunBefore_NobodyTakesIt(bool waits)
    {
        // Arrange
        _ = docker.Engine;
        var options = new DockerEngineOptions { ReadinessTimeout = Eventually.Limit };
        var endpoint = EngineEndpointResolver.ForThisProcess.Resolve(options);
        var late = new LateEngine(EngineTransport.CreateHandler(endpoint));
        var client = new EngineClient(late, options, endpoint);
        await using var engine = new DockerEngine(client, new DockerCli(options, endpoint), options, endpoint) { IsDockerDesktop = true };
        await using var container = await engine.CreateContainerAsync(TinyWebServer.Options);
        await container.StartAsync();
        late.OldPort = (await container.GetHostEndpointAsync(80)).Port;
        await container.KillAsync();
        await container.StartAsync();

        // Act
        if (waits)
            await container.WaitForHttpAsync(80, TinyWebServer.PathOf(container));

        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.NotEqual(late.OldPort, port);
        Assert.Contains($"0.0.0.0:{port}", await ListHostPortsAsync(container));
    }

    // Docker Desktop is late when it has much to do, so several at the same time.
    [Fact]
    public async Task GetHostEndpointAsync_NobodyLookedAtTheRunBefore_IsThePortOfThisRun()
    {
        var engine = docker.Engine;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            // Arrange
            await using var container = await engine.CreateContainerAsync(TinyWebServer.Options);
            await container.StartAsync();
            await container.KillAsync();
            await container.StartAsync();
            var watch = Stopwatch.StartNew();

            // Act
            var port = (await container.GetHostEndpointAsync(80)).Port;

            // Assert: after five seconds the docker command names the new port too.
            var rest = TimeSpan.FromSeconds(5) - watch.Elapsed;
            if (rest > TimeSpan.Zero)
                await Task.Delay(rest);

            Assert.Contains($"0.0.0.0:{port}", await ListHostPortsAsync(container));
        }));
    }

    // As in a Compose project, where every test asks for the container of a service. Nobody would wait for ten seconds in every test.
    [Fact]
    public async Task GetHostEndpointAsync_NewObjectForEveryRestart_StillKnowsTheOldPort()
    {
        // Arrange
        await using var created = await docker.Engine.CreateContainerAsync(TinyWebServer.Options);
        await created.StartAsync();
        await created.GetHostEndpointAsync(80);

        for (var restart = 1; restart <= 2; restart++)
        {
            var container = await docker.Engine.GetContainerAsync(created.Id);
            await container.KillAsync();
            await container.StartAsync();
            var watch = Stopwatch.StartNew();

            // Act
            var port = (await container.GetHostEndpointAsync(80)).Port;

            // Assert
            Assert.True(watch.Elapsed < ChosenPorts.LongestDelay / 2, $"Restart {restart} took {watch.Elapsed}.");
            Assert.Contains($"0.0.0.0:{port}", await ListHostPortsAsync(container));
        }
    }

    private static async Task<string[]> ListHostPortsAsync(DockerContainer container) =>
        (await DockerCommand.RunAsync("port", container.Id, "80/tcp")).Split('\n');

    // Behaves like Docker Desktop under load: after a quick restart the first two inspections still name the old host port.
    private sealed class LateEngine(HttpMessageHandler engine) : DelegatingHandler(engine)
    {
        private int _inspections;

        public int? OldPort { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = await base.SendAsync(request, cancellationToken);
            if (OldPort is null || !request.RequestUri!.AbsolutePath.EndsWith("/json", StringComparison.Ordinal) || ++_inspections > 2)
                return answer;

            var inspection = await answer.Content.ReadAsStringAsync(cancellationToken);
            answer.Content = new StringContent(
                Regex.Replace(inspection, """(?<="HostPort":")\d+""", $"{OldPort}"), Encoding.UTF8, "application/json");
            return answer;
        }
    }
}
