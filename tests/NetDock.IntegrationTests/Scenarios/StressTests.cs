using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace NetDock.IntegrationTests.Scenarios;

/// <summary>Many containers at the same time, each created, started, killed, started again and removed.</summary>
[Collection<StressCollection>]
public sealed class StressTests(EngineFixture docker, ITestOutputHelper output)
{
    // 8x3 always fails if a wait keeps the port of the previous run. STRESS_SIZE=16x20 means 16 containers in each of 20 rounds.
    private static readonly int[] Size = [.. (Environment.GetEnvironmentVariable("STRESS_SIZE") ?? "8x3").Split('x').Select(int.Parse)];

    [Fact]
    public async Task Containers_ManyAtTheSameTimeAgainAndAgain_NeverFailAndLeaveNothingBehind()
    {
        // Arrange
        _ = docker.Engine;
        var (workers, rounds) = (Size[0], Size[1]);
        var purpose = TestRun.UniqueName("stress");
        var failures = new ConcurrentQueue<Exception>();
        var volumes = new ConcurrentQueue<string>();
        var usage = new List<(long Connections, int Handles)>();
        await using var engine = await DockerEngine.ConnectAsync(
            new DockerEngineOptions { ReadinessTimeout = Eventually.Limit, CleanupFailed = failures.Enqueue });
        using var connections = new OpenConnections();
        using var process = Process.GetCurrentProcess();

        // Act
        for (var round = 1; round <= rounds; round++)
        {
            var start = Stopwatch.GetTimestamp();
            await using (var network = await engine.CreateNetworkAsync($"{purpose}-{round}"))
            {
                var options = TinyWebServer.Options with
                {
                    Network = network.Name,
                    Labels = new Dictionary<string, string> { ["purpose"] = purpose, [TestRun.LabelName] = TestRun.Id },
                    // An anonymous volume, as the images of many databases declare one.
                    ConfigureRequest = request => request["Volumes"] = new JsonObject { ["/data"] = new JsonObject() },
                };
                await Task.WhenAll(Enumerable.Range(0, workers).Select(async _ =>
                {
                    try
                    {
                        volumes.Enqueue(await LiveAsync(engine, options));
                    }
                    catch (Exception exception)
                    {
                        failures.Enqueue(exception);
                    }
                }));
            }

            var time = Stopwatch.GetElapsedTime(start);
            var open = await connections.CountForgottenAsync();

            // The handles of garbage come and go at any time and would hide a leak.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            process.Refresh();
            usage.Add((open, process.HandleCount));
            output.WriteLine($"Round {round}: {time.TotalSeconds:F1} s, {open} connections, {process.HandleCount} handles");
        }

        // Assert
        Assert.True(failures.All(f => f.Message.Contains("has active endpoints", StringComparison.Ordinal)), string.Join("\n\n", failures));
        foreach (var failure in failures)
            TestContext.Current.AddWarning(failure.Message);

        // An older engine can keep an empty network for good. The library reports it, and leaves no other.
        var networks = await DockerCommand.RunAsync("network", "ls", "--format", "{{.Name}}", "--filter", $"name={purpose}");
        var stuck = await LeftoverNetworks.RemoveAsync(networks.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(networks, string.Join('\n', stuck));
        Assert.Equal(stuck.Length, failures.Count);
        Assert.Empty(await DockerCommand.RunAsync("ps", "--all", "--quiet", "--filter", $"label=purpose={purpose}"));
        Assert.Equal(workers * rounds, volumes.Distinct().Count());
        Assert.Empty(await TestContainer.FindVolumesAsync([.. volumes]));
        Assert.All(usage, u => Assert.Equal(0, u.Connections));

        // The runtime itself opens up to 20 handles in a round, so the limit stays above that with few containers too. One forgotten
        // handle per request would add about 12 for each container.
        var limit = Math.Max(32, 4 * workers);
        var smallestGrowth = usage.Zip(usage.Skip(1), (before, after) => after.Handles - before.Handles).Min();
        Assert.True(smallestGrowth < limit, $"Every round left at least {smallestGrowth} handles open. Fewer than {limit} are normal.");
    }

    // Runs a container through its whole life and returns the name of its anonymous volume.
    private static async Task<string> LiveAsync(DockerEngine engine, ContainerOptions options)
    {
        await using var container = await engine.CreateContainerAsync(options);
        var volume = await TestContainer.GetVolumeAsync(container);
        await StartAsync(run: 1);
        await container.KillAsync();
        await StartAsync(run: 2);
        await container.RemoveAsync();
        return volume;

        async Task StartAsync(int run)
        {
            await container.StartAsync();
            var answer = container.WaitForHttpAsync(80, TinyWebServer.PathOf(container));
            await container.WaitForLogAsync("Ready");
            Assert.Equal(run, await container.ReadLogsAsync().CountAsync(l => l.Text == "Ready"));
            await answer;
        }
    }
}
