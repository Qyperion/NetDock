using NetDock;
using NetDock.Containers;
using NetDock.Logs;

using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Documentation.Examples;

internal static class ContainersExamples
{
    internal static async Task OptionsAsync(DockerEngine docker)
    {
        // snippet: Containers.Options
        await using var sql = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "mcr.microsoft.com/mssql/server:2022-latest",
            Name = "orders-sql",
            ReplaceExisting = true,
            Environment = { ["ACCEPT_EULA"] = "Y", ["MSSQL_SA_PASSWORD"] = "<Strong!Passw0rd>" },
            Ports = [new PortBinding(1433)],
            BindMounts = [new BindMount("scripts", "/scripts") { ReadOnly = true }],
            Tmpfs = { ["/var/opt/mssql/data"] = "uid=10001,gid=0,mode=0700" },
        });
        // endsnippet
    }

    internal static async Task KeepAsync(DockerEngine docker)
    {
        // snippet: Containers.Keep
        var sql = await docker.GetOrCreateContainerAsync(new ContainerOptions
        {
            Image = "mcr.microsoft.com/mssql/server:2022-latest",
            Name = "orders-tests-sql",
            ReplaceExisting = true,
            Environment = { ["ACCEPT_EULA"] = "Y", ["MSSQL_SA_PASSWORD"] = "<Strong!Passw0rd>" },
            Ports = [new PortBinding(1433) { HostAddress = IPAddress.Loopback }],
        });
        await sql.StartAsync();
        // endsnippet
    }

    internal static async Task StartAgainAsync(DockerContainer redis)
    {
        // snippet: Containers.StartAgain
        await redis.KillAsync();
        await redis.StartAsync();
        await redis.WaitForLogAsync("Ready to accept connections");
        var endpoint = await redis.GetHostEndpointAsync(6379);
        // endsnippet
    }

    internal static void Loopback()
    {
        // snippet: Containers.Loopback
        var options = new ContainerOptions
        {
            Image = "redis:alpine",
            Ports = [new PortBinding(6379) { HostAddress = IPAddress.Loopback }],
        };
        // endsnippet
    }

    internal static async Task NetworkAsync(DockerEngine docker)
    {
        // snippet: Containers.Network
        await using var network = await docker.CreateNetworkAsync("orders-tests");
        await using var redis = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Network = network.Name,
            NetworkAliases = ["cache"],
        });
        await using var client = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Network = network.Name,
            Command = ["redis-cli", "-h", "cache", "ping"],
        });
        // endsnippet
    }

    internal static ContainerOptions Template()
    {
        // snippet: Containers.Template
        var template = new ContainerOptions { Image = "orders-api:test", Environment = { ["MODE"] = "test" } };
        var second = template with { Name = "orders-2" };
        second.Environment["PORT"] = "8082";
        // endsnippet
        return second;
    }

    internal static async Task VolumeAsync(DockerEngine docker)
    {
        // snippet: Containers.Volume
        await using var data = await docker.CreateVolumeAsync("orders-data");
        await using var redis = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Volumes = [new VolumeMount(data.Name, "/data")],
        });
        // endsnippet
    }

    internal static async Task PauseAsync(DockerContainer api)
    {
        // snippet: Containers.Pause
        var endpoint = await api.GetHostEndpointAsync(8080);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };

        await api.PauseAsync();
        await Assert.ThrowsAsync<TaskCanceledException>(() => client.GetAsync($"http://{endpoint}/orders"));
        await api.UnpauseAsync();
        // endsnippet
    }

    internal static async Task ExecuteAsync(DockerContainer redis)
    {
        // snippet: Containers.Execute
        var result = await redis.ExecuteAsync(["redis-cli", "set", "greeting", "it's \"quoted\""]);
        Console.WriteLine(result.EnsureSuccess().Output);
        // endsnippet
    }

    internal static async Task ExecuteWithOptionsAsync(DockerContainer sql, string password)
    {
        // snippet: Containers.ExecuteOptions
        var script = await sql.ExecuteAsync(
            ["/opt/mssql-tools18/bin/sqlcmd", "-C", "-b", "-U", "sa", "-i", "/scripts/orders.sql"],
            new ExecuteOptions { Environment = { ["SQLCMDPASSWORD"] = password } });
        script.EnsureSuccess();
        // endsnippet
    }

    internal static async Task FollowLogAsync(DockerContainer redis, CancellationToken cancellationToken)
    {
        // snippet: Containers.Log
        await foreach (var line in redis.ReadLogsAsync(new LogOptions { Follow = true }, cancellationToken))
            Console.WriteLine($"{line.Source}: {line.Text}");
        // endsnippet
    }

    internal static async Task CopyInAsync(DockerEngine docker)
    {
        // snippet: Containers.CopyIn
        await using var redis = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Command = ["redis-server", "/etc/redis/redis.conf"],
        });
        await redis.WriteFileAsync("/etc/redis/redis.conf", "maxmemory 64mb\n");
        await redis.CopyToAsync("testdata/dump.rdb", "/data/dump.rdb");
        await redis.StartAsync();
        // endsnippet
    }

    internal static async Task CopyOutAsync(DockerContainer api, string results)
    {
        // snippet: Containers.CopyOut
        await api.CopyFromAsync("/app/logs", Path.Combine(results, "api-logs"));
        var report = await api.ReadFileAsync("/app/report.pdf");
        // endsnippet
    }

    internal static async Task ExistingAsync(DockerEngine docker)
    {
        // snippet: Containers.Existing
        foreach (var summary in await docker.ListContainersAsync(new ContainerFilter { Network = "orders-tests" }))
        {
            var container = await docker.GetContainerAsync(summary.Id);
            await container.StopAsync();
        }
        // endsnippet
    }

    internal static async Task CleanUpAsync(DockerEngine docker)
    {
        // snippet: Containers.CleanUp
        // Once, at the start of the run: later this would also remove the containers of its other tests.
        // The directory tells the runs of two checkouts on one machine apart.
        var labels = new Dictionary<string, string> { ["orders-tests"] = AppContext.BaseDirectory };
        await docker.RemoveContainersAsync(new ContainerFilter { Labels = labels });

        await using var redis = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Labels = labels,
        });
        // endsnippet
    }

    internal static void CancelKeyPress(DockerContainer redis)
    {
        // snippet: Containers.CancelKeyPress
        Console.CancelKeyPress += (_, _) => redis.DisposeAsync().AsTask().Wait();
        // endsnippet
    }

    internal static async Task SamePortAsync(DockerEngine docker)
    {
        // snippet: Containers.SamePort
        static int FindFreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        var port = FindFreePort();
        await using var mongo = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "mongo:8",
            Command = ["--replSet", "rs0", "--bind_ip_all", "--port", $"{port}"],
            Ports = [new PortBinding(port) { HostPort = port }],
        });
        await mongo.StartAsync();
        await mongo.WaitForPortAsync(port);
        var member = $$"""{ _id: "rs0", members: [{ _id: 0, host: "localhost:{{port}}" }] }""";
        (await mongo.ExecuteAsync(["mongosh", "--port", $"{port}", "--eval", $"rs.initiate({member})"])).EnsureSuccess();
        // endsnippet
    }

    internal static void ConfigureRequest()
    {
        // snippet: Containers.ConfigureRequest
        var options = new ContainerOptions
        {
            Image = "redis:alpine",
            ConfigureRequest = request =>
            {
                request["HostConfig"]!["Memory"] = 256 * 1024 * 1024;
                request["Healthcheck"] = new JsonObject
                {
                    ["Test"] = new JsonArray("CMD", "redis-cli", "ping"),
                    ["Interval"] = 1_000_000_000, // nanoseconds
                };
            },
        };
        // endsnippet
    }

    internal static void RestartPolicy()
    {
        // snippet: Containers.RestartPolicy
        var options = new ContainerOptions
        {
            Image = "redis:alpine",
            ConfigureRequest = request =>
                request["HostConfig"]!["RestartPolicy"] = new JsonObject { ["Name"] = "on-failure" },
        };
        // endsnippet
    }
}
