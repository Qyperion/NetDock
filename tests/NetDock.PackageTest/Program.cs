using NetDock;
using NetDock.Compose;
using NetDock.Containers;
using NetDock.Images;

// Trimming and native compilation can remove code that only a run misses, above all what reads and writes JSON. Any failure is an
// exception and ends the program with an exit code other than zero.
var run = Guid.NewGuid().ToString("N")[..8];
var labels = new Dictionary<string, string> { ["integration-test-run"] = run };

await using var docker = await DockerEngine.ConnectAsync();
await using var network = await docker.CreateNetworkAsync($"test-{run}-package");
await using var volume = await docker.CreateVolumeAsync($"test-{run}-package");
await using var redis = await docker.CreateContainerAsync(new ContainerOptions
{
    Image = "redis:alpine",
    Command = ["redis-server", "/etc/redis/redis.conf"],
    Network = network.Name,
    Volumes = [new VolumeMount(volume.Name, "/data")],
    Ports = [new PortBinding(6379)],
    Labels = labels,
});

await redis.WriteFileAsync("/etc/redis/redis.conf", "maxclients 77\n");
await redis.StartAsync();
await redis.WaitForLogAsync("Ready to accept connections");
await redis.WaitForCommandAsync(["redis-cli", "ping"]);
var answer = (await redis.ExecuteAsync(["redis-cli", "config", "get", "maxclients"])).EnsureSuccess().Output;
var listed = (await docker.ListContainersAsync(new ContainerFilter { Labels = labels })).Single();
if (answer != "maxclients\n77\n" || listed.Id != redis.Id)
    throw new InvalidOperationException($"Redis answered '{answer}', and the list has {listed}.");

var directory = Directory.CreateTempSubdirectory();
var file = Path.Combine(directory.FullName, "compose.yaml");
await File.WriteAllTextAsync(file, $"""
    services:
      cache:
        image: redis:alpine
        labels: [integration-test-run={run}]
        volumes: [data:/data]
    volumes:
      data:
    """);
await using (var project = await docker.StartComposeProjectAsync(new ComposeOptions { Files = [file] }))
    await (await project.GetContainerAsync("cache")).WaitForLogAsync("Ready to accept connections");

await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Dockerfile"), "FROM scratch\nCOPY compose.yaml /\n");
var image = await docker.BuildImageAsync(new ImageBuildOptions { Tag = $"test-{run}-package", ContextPath = directory.FullName });
await image.RemoveAsync();

directory.Delete(recursive: true);
Console.WriteLine($"The package works. Redis listened on port {(await redis.GetHostEndpointAsync(6379)).Port}.");
