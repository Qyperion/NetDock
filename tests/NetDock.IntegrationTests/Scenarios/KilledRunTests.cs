using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace NetDock.IntegrationTests.Scenarios;

/// <summary>A run that is killed removes nothing. The next one finds by a label what is left.</summary>
public sealed class KilledRunTests(EngineFixture docker)
{
    // Set in a second process of this assembly, in which the same test plays the run that is killed.
    private const string RoleVariable = "RUN_UNTIL_KILLED";
    private const string Mark = "waiting-to-be-killed";

    [Fact]
    public async Task RemoveContainersAsync_LabelOfAKilledRun_RemovesItsContainersAndNoOthers()
    {
        var engine = docker.Engine;
        if (Environment.GetEnvironmentVariable(RoleVariable) is not null)
        {
            await RunUntilKilledAsync(engine);
            return;
        }

        // Arrange
        await using var other = await engine.CreateContainerAsync(TestContainer.Options("sleep", "600"));
        await other.StartAsync();
        var (run, networkName) = await KillARunAsync();
        await using var name = new NetworkName(networkName);
        var left = await FindContainersAsync(run);
        Assert.Equal(2, left.Length);
        try
        {
            var volumes = await Task.WhenAll(left.Select(id => TestContainer.GetVolumeAsync(new DockerContainer(engine, id, id))));

            // Act
            var removed = await engine.RemoveContainersAsync(new ContainerFilter { Labels = { [TestRun.LabelName] = run } });
            var network = await engine.GetOrCreateNetworkAsync(networkName);
            await network.RemoveAsync();

            // Assert
            Assert.Equal(2, removed);
            Assert.Empty(await FindContainersAsync(run));
            Assert.Empty(await TestContainer.FindVolumesAsync(volumes));
            Assert.Empty(await name.FindAsync());
            Assert.Equal("true", await DockerCommand.RunAsync("inspect", "--format", "{{.State.Running}}", other.Id));
        }
        finally
        {
            await DockerCommand.RunAsync(["rm", "--force", "--volumes", .. left]);
        }
    }

    // Creates a network, a stopped and a running container, and waits in vain, as a run does that somebody ends in the debugger.
    private static async Task RunUntilKilledAsync(DockerEngine engine)
    {
        await using var network = await engine.CreateNetworkAsync(TestRun.UniqueName("network"));
        var options = TestContainer.Options("sleep", "600") with
        {
            Network = network.Name,
            ConfigureRequest = request => request["Volumes"] = new JsonObject { ["/data"] = new JsonObject() },
        };
        await using var created = await engine.CreateContainerAsync(options);
        await using var running = await engine.CreateContainerAsync(options);
        await running.StartAsync();
        Console.WriteLine($"{Mark} {TestRun.Id} {network.Name}");

        // The limit is for the case that the first process dies before it kills this one.
        await running.WaitForLogAsync("Ready", TimeSpan.FromMinutes(2));
    }

    // Starts the second process and kills it as soon as it has created everything. Returns the value of its label and the name of
    // its network.
    private static async Task<(string Run, string NetworkName)> KillARunAsync()
    {
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["-noColor", "-class", typeof(KilledRunTests).FullName!])
        {
            Environment = { [RoleVariable] = "1" },
            RedirectStandardOutput = true,
        })!;
        var output = new StringBuilder();
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.Split(' ') is [Mark, var run, var networkName])
            {
                process.Kill();
                await process.WaitForExitAsync();
                return (run, networkName);
            }

            output.AppendLine(line);
        }

        throw new InvalidOperationException($"The second process ended by itself:\n{output}");
    }

    private static async Task<string[]> FindContainersAsync(string run)
    {
        var ids = await DockerCommand.RunAsync("ps", "--all", "--quiet", "--no-trunc", "--filter", $"label={TestRun.LabelName}={run}");
        return ids.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
