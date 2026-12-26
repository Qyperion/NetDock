using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Scenarios;

/// <summary>The library from the first call to the last, as a test run would use it: a web server and its cache.</summary>
public sealed class FullScenarioTests(EngineFixture fixture)
{
    // Answers every request with the greeting that it finds in the cache.
    private const string WebServer =
        """
        echo Serving
        exec nc -lk -p 80 -e sh -c '
            while read -r header && [ ${#header} -gt 1 ]; do :; done
            printf "HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n"
            redis-cli -h "$CACHE" GET greeting'
        """;

    [Fact]
    public async Task Scenario_WebServerAndItsCache_WorkTogetherAfterARestartAndLeaveNothingBehind()
    {
        // Arrange: without Docker, the first line skips the test.
        _ = fixture.Engine;
        using var http = new HttpClient();

        // Act: connect to the engine that the docker command uses.
        await using var docker = await DockerEngine.ConnectAsync();

        // Containers in the same network reach each other by name.
        await using var network = await docker.CreateNetworkAsync(TestRun.UniqueName("network"));

        // The cache tells in its log when it is ready. The label tells to which run it belongs: see KilledRunTests.
        await using var cache = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Name = TestRun.UniqueName("cache"),
            Network = network.Name,
            Labels = { [TestRun.LabelName] = TestRun.Id },
        });
        await cache.StartAsync();
        await cache.WaitForLogAsync("Ready to accept connections");

        // A command in the container gives it something to do.
        var command = await cache.ExecuteAsync(["redis-cli", "SET", "greeting", "Hello from the cache"]);
        command.EnsureSuccess();

        // The web server is ready when it answers. Docker chooses its port on this machine.
        await using var web = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Name = TestRun.UniqueName("web"),
            Network = network.Name,
            Command = ["sh", "-c", WebServer],
            Environment = { ["CACHE"] = cache.Name },
            Ports = [new PortBinding(80)],
            Labels = { [TestRun.LabelName] = TestRun.Id },
        });
        await web.StartAsync();
        var address = await web.WaitForHttpAsync(80);

        // Assert: the web server reaches the cache by name, and the cache the web server.
        Assert.Equal("Hello from the cache\n", await http.GetStringAsync($"http://{address}/"));
        var page = await cache.ExecuteAsync(["wget", "-q", "-O", "-", $"http://{web.Name}/"]);
        Assert.Equal("Hello from the cache\n", page.EnsureSuccess().Output);

        Assert.Equal("Hello from the cache", await DockerCommand.RunAsync("exec", cache.Id, "redis-cli", "GET", "greeting"));
        Assert.StartsWith($"0.0.0.0:{address.Port}", await DockerCommand.RunAsync("port", web.Id, "80/tcp"), StringComparison.Ordinal);
        var members = await DockerCommand.RunAsync("network", "inspect", "--format", "{{range .Containers}}{{.Name}} {{end}}", network.Id);
        Assert.Equal([cache.Name, web.Name], members.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order());

        // Act: the web server dies and starts again. Docker may choose another port now.
        await web.KillAsync();
        await web.StartAsync();
        address = await web.WaitForHttpAsync(80);
        var log = await web.ReadLogsAsync().Select(l => l.Text).ToListAsync();

        // Assert
        Assert.Equal("Hello from the cache\n", await http.GetStringAsync($"http://{address}/"));
        Assert.StartsWith($"0.0.0.0:{address.Port}", await DockerCommand.RunAsync("port", web.Id, "80/tcp"), StringComparison.Ordinal);
        Assert.Equal(["Serving", "Serving"], log);
        Assert.Equal(await DockerCommand.RunAsync("logs", web.Id), string.Join('\n', log));

        // Act: "await using" removes everything at the end of the method, also after a failure. Here it happens earlier, to
        // check the result.
        await web.DisposeAsync();
        await cache.DisposeAsync();
        await network.DisposeAsync();

        // Assert
        Assert.Empty(await DockerCommand.RunAsync("ps", "--all", "--quiet", "--filter", $"name=^/{web.Name}$", "--filter", $"name=^/{cache.Name}$"));
        Assert.Empty(await DockerCommand.RunAsync("network", "ls", "--quiet", "--filter", $"name=^{network.Name}$"));
    }
}
