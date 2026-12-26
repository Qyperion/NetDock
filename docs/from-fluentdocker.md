# Coming from FluentDocker

This page shows what replaces what when your tests move from
[FluentDocker](https://github.com/mariotoffia/FluentDocker) to NetDock. The names on the left are those of version 3.
Where version 2, the package `Ductus.FluentDocker`, has another name or other arguments, they stand in brackets. The
[README](../README.md#comparison-with-fluentdocker) compares the two libraries.

## The same container in both

FluentDocker 3:

```cs
using var kernel = await FluentDockerKernel.Create(NullLoggerFactory.Instance)
    .WithDockerCli("docker", d => d.AsDefault())
    .BuildAsync();

await using var results = await new Builder()
    .WithinDockerCli("docker", kernel)
    .UseContainer(c => c
        .UseImage("postgres:17-alpine")
        .WithEnvironment("POSTGRES_PASSWORD", "secret")
        .ExposePort("5432")
        .WaitForPort("5432/tcp", 30000))
    .BuildAsync();

var endpoint = results.Containers.First().ToHostExposedEndpoint("5432/tcp");
```

NetDock:

<!-- snippet: FromFluentDocker -->
```csharp
await using var docker = await DockerEngine.ConnectAsync();
await using var postgres = await docker.CreateContainerAsync(new ContainerOptions
{
    Image = "postgres:17-alpine",
    Environment = { ["POSTGRES_PASSWORD"] = "secret" },
    Ports = [new PortBinding(5432)],
});

await postgres.StartAsync();
await postgres.WaitForCommandAsync(["pg_isready", "--host", "localhost"]);
var endpoint = await postgres.GetHostEndpointAsync(5432);
```

- There is no kernel, no driver and no builder. One connection creates everything, and every method is asynchronous.
  `DockerEngineOptions` has the address of the engine, the certificates and, in place of a logger, the callback `Log`.
- Creating, starting and waiting are three calls. So files can go into the container before it starts, and after a
  restart your code waits again with the same method.
- `WaitForPort()` returns as soon as Docker has opened the port of the host. In this example PostgreSQL does not answer
  yet at that moment, so here `pg_isready` asks the server.

## Options of a container

| FluentDocker | NetDock |
|---|---|
| `UseImage("redis:alpine")` | `Image = "redis:alpine"` |
| `WithName("cache")` | `Name = "cache"` |
| `WithEnvironment("TZ", "UTC")` (`"TZ=UTC"`) | `Environment = { ["TZ"] = "UTC" }` |
| `ExposePort("6379")` (`6379`) | `Ports = [new PortBinding(6379)]` |
| `ExposePort(16379, 6379)` | `Ports = [new PortBinding(6379) { HostPort = 16379 }]` |
| `WithCommand("redis-server", "--save", "")` (`Command`) | `Command = ["redis-server", "--save", ""]` |
| `WithEntrypoint("/run.sh")` | `Entrypoint = ["/run.sh"]` |
| `WithVolume("/src/scripts", "/scripts")` (`Mount`) | `BindMounts = [new BindMount("/src/scripts", "/scripts")]` |
| `WithVolume("data", "/data")` (`MountVolume`) | `Volumes = [new VolumeMount("data", "/data")]` |
| only version 2: `MountType.ReadOnly` | `{ ReadOnly = true }` after the `BindMount` or `VolumeMount` |
| `WithTmpfs("/data")` (`MountTmpfs`) | `Tmpfs = { ["/data"] = "" }` |
| `WithNetwork("tests")` (`UseNetwork`) | `Network = "tests"` |
| `WithNetworkAlias("tests", "cache")` (`UseNetworksWithAlias("cache", "tests")`) | `Network = "tests", NetworkAliases = ["cache"]` |
| `WithNetworkMode("host")` | `Network = "host"` |
| `WithLabel("team", "orders")` (`"team=orders"`) | `Labels = { ["team"] = "orders" }` |
| `WithWorkingDirectory("/app")` (`UseWorkDir`) | `WorkingDirectory = "/app"` |
| `WithUser("1000")` (`AsUser`) | `User = "1000"` |
| only version 2: `UseUlimit` | `Ulimits = [new Ulimit("nofile", 1024, 2048)]` |
| `DestroyIfExists()` (`DeleteIfExists`) | `ReplaceExisting = true`, which also removes a container that runs |
| `ForcePullImage()` (`UseImage(…, force: true)`) | `PullPolicy = PullPolicy.Always` |
| `WithHostname` (`WithHostName`), `WithMemoryLimit`, `WithRestartPolicy`, `WithPrivileged` (`IsPrivileged`), `WithCapAdd` (`UseCapability`) and others | [the JSON of the request](containers.md#settings-without-an-option) |
| `ReuseIfExists()` with `KeepContainer()` and `KeepRunning()` | [`GetOrCreateContainerAsync`](containers.md#a-container-for-several-runs) in place of `CreateContainerAsync` |
| `WithLink("db")` (`Link`) | [a network](containers.md#networks) for both containers, where the name of each leads to it |
| `WithAutoRemove()`, `DeleteVolumeOnDispose()` (`RemoveVolumesOnDispose`) | nothing: disposing removes the container and its anonymous volumes |

## Waits

They are methods of the container, for use after `StartAsync`. The `timeout` is a `TimeSpan`, by default one minute.
Most waits of version 2 have no limit unless you give them one.

| FluentDocker | NetDock |
|---|---|
| `WaitForLogMessage("ready")` (`WaitForMessageInLog`) | `WaitForLogAsync("ready")` |
| `WaitForHttp("8080/tcp", "/health")` (`"http://localhost:18080/health"`) | `WaitForHttpAsync(8080, "/health")`, with the port in the container |
| `WaitForPort("6379/tcp")` | `WaitForPortAsync(6379)` |
| `WaitForHealthy()` | `WaitForHealthyAsync()` |
| `WaitForProcess("postgres")` | `WaitForCommandAsync(["pgrep", "-f", "postgres"])` if the image has `pgrep`, or better a command that asks the server, such as `pg_isready` |
| `Wait((service, count) => …)` | `WaitUntilAsync(async cancellationToken => …)`, where `true` means ready, and `false` or an exception not yet |

## A container that runs

| FluentDocker | NetDock |
|---|---|
| `results.Containers.First()` | the object that `CreateContainerAsync` returns |
| `ToHostExposedEndpoint("6379/tcp")` | `GetHostEndpointAsync(6379)`, with `Host` and `Port` |
| `StartAsync()`, `StopAsync()`, `KillAsync()`, `PauseAsync()` | the same names; `UnpauseAsync()` ends a pause |
| `ExecuteAsync("redis-cli ping")` (`Execute`) | `ExecuteAsync(["redis-cli", "ping"])`, with `ExitCode`, `Output` and `Error` |
| `GetLogsAsync()` (`Logs`) | `await foreach (var line in redis.ReadLogsAsync())` |
| `CopyToAsync(hostPath, containerPath)` (`CopyTo`, with the paths the other way round) | `CopyToAsync(hostPath, containerPath)` |
| `CopyToAsync(containerPath, bytes)` | `WriteFileAsync(containerPath, bytes)` |
| `CopyFromToPathAsync(containerPath, hostPath)` (`CopyFrom`) | `CopyFromAsync(containerPath, hostPath)` |
| `CopyFromAsync(containerPath)` | `ReadFileAsync(containerPath)` |
| `InspectAsync()` (`GetConfiguration`) | `GetStateAsync()`, with the status, the exit code and the health |
| `CopyToOnStart` (`CopyOnStart`) | `CopyToAsync` before `StartAsync` |
| `ExecuteOnRunning` | `ExecuteAsync` after the wait |
| `ExecuteOnDisposing` | `ExecuteAsync` before your code disposes the container |
| `CopyFromOnDispose` (`CopyOnDispose`) | `StopAsync` and then `CopyFromAsync`, before your code disposes the container |
| `IHostService.GetContainersAsync()` (`GetContainers`) | `docker.ListContainersAsync()` and `docker.GetContainerAsync("cache")` |

## Networks, volumes and images

| FluentDocker | NetDock |
|---|---|
| `UseNetwork(n => n.WithName("tests").RemoveOnDispose())` | `await using var network = await docker.CreateNetworkAsync("tests")`, or `GetOrCreateNetworkAsync` if it may exist |
| `UseVolume(v => v.WithName("data").RemoveOnDispose())` | `await using var volume = await docker.CreateVolumeAsync("data")`, or `GetOrCreateVolumeAsync` if it may exist |
| `UseImage("orders:test", i => i.FromFile("Dockerfile").WithBuildContext("."))` (`DefineImage`) | `await docker.BuildImageAsync(new ImageBuildOptions { Tag = "orders:test", ContextPath = "." })` |
| a Dockerfile written in C#, with `From`, `Run` and `Copy` | an ordinary `Dockerfile`; `ToDockerfileString()` of FluentDocker gives you its text |
| only version 2: `WithCredential` | `docker login`, once on the machine |

## Compose files

| FluentDocker | NetDock |
|---|---|
| `UseCompose(c => c.WithComposeFile("compose.yaml"))` (`FromFile`) | `await using var orders = await docker.StartComposeProjectAsync(new ComposeOptions { Files = ["compose.yaml"] })` |
| `WithProjectName("orders")` (`ServiceName`) | nothing: every start gets a [name of its own](compose.md#the-name-of-the-project), unless you set `ProjectName` |
| `WithEnvironment("TAG", "test")` (`"TAG=test"`) | `Environment = { ["TAG"] = "test" }`, and `SecretEnvironment` for passwords |
| `WithProfiles("debug")` | `Environment = { ["COMPOSE_PROFILES"] = "debug" }` |
| `ForServices("db")` | `Services = ["db"]` |
| `WithBuild()` (`ForceBuild`) | `Build = true` |
| `WithWait()` (`WaitForHealthy`, `WaitForHttp` and others) | the waits of the container that `orders.GetContainerAsync("api")` gives |
| `ExecuteAsync("db", ["psql", "--list"])` | `ExecuteAsync(["psql", "--list"])` of the container that `orders.GetContainerAsync("db")` gives |
| `WithRemoveVolumes()`, `WithRemoveOrphans()` (`RemoveOrphans`), `WithForceRecreate()` (`ForceRecreate`) | nothing: disposing the project removes what Compose has created for it |

## Test fixtures

One base class, `DockerFixture`, takes the place of `XunitContainerFixtureBase`, `NUnitContainerFixtureBase`,
`MsTestContainerFixtureBase` and `FluentDockerTestBase`. It needs no package for each framework. Its `StartAsync`
creates, starts and waits, and `Own` takes what it has to remove at the end: see
[getting started](getting-started.md#one-container-for-many-tests). Many tests share one fixture, while
`FluentDockerTestBase` starts a new container for every test.

## What works differently

Waits:

- **`WaitForPortAsync` looks into the container.** A process has to listen there, and
  [not only on `127.0.0.1`](readiness.md#a-port). The image needs the program `cat`.
- **`WaitForHttpAsync` does not follow redirects.** With [`isReady`](readiness.md#http) your code can accept other
  statuses than 200 to 299.
- **`WaitForHealthyAsync` goes on after a failed health check**, because a later one can pass. FluentDocker 3 gives up
  then.
- **A wait that fails throws `ContainerNotReadyException`**, with the exit code and the end of the log. All other
  [errors](errors.md) are a `DockerException`.

Options, commands and files:

- **Some options take effect only now.** With the `docker` command, FluentDocker 3.1.0 does
  [not pass on](../README.md#behavior) `WithEntrypoint`, `WithTmpfs`, `WithNetworkAlias`, `WithCapAdd` and some others.
- **Values need no quotes and no escaping.** Remove what your code has added for the command line.
- **The host path of a `BindMount` has to exist.** With FluentDocker, Docker creates a missing one as an empty
  directory.
- **The result of a command has its exit code.** A command that fails does not throw, but `EnsureSuccess()` of the
  result does. As before, no shell reads the command, so a pipe needs one: `["sh", "-c", "ps | grep redis"]`.
- **In a copy, both paths are those of the file or the directory itself**, never of the directory into which it goes.

The end:

- **Disposing kills the container.** Call `StopAsync` first if the process has something to save.
- **Disposing a network or a volume removes it**, unless `GetOrCreate…` has found it. To keep it, as FluentDocker 3 does
  without `RemoveOnDispose()`, do not dispose it.
- **Disposing an object from `GetContainerAsync` leaves its container alone.**
- **A container from `GetOrCreateContainerAsync` stays and runs** until your code calls `RemoveAsync`. If its settings
  or its image have changed, or if FluentDocker has created it, the call fails, or replaces it with
  `ReplaceExisting = true`.

## What NetDock does not have

- Podman, Swarm, Kubernetes files, SSH, Windows containers, and .NET before version 10
- pulls and builds without the `docker` command
- signing in to a registry, pushing, tagging, saving and listing images: the `docker` command does that
- Dockerfiles written in C#
- a platform for one container: the environment variable `DOCKER_DEFAULT_PLATFORM` sets it for all
- statistics, events, the export of a container, and what `docker inspect` tells about it beyond its state
- networks with a subnet, a gateway or labels: create one with `docker network create`, and `GetOrCreateNetworkAsync`
  takes it
- a second network for a container
- a wait for HTTPS or for the content of an answer: write the check in `WaitUntilAsync`
- scaling a Compose service, and taking over a Compose project that runs already
