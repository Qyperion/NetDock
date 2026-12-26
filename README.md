<div align="center">

<img src="src/icon.png" alt="" width="128" height="128">

# NetDock

Runs Docker containers from .NET code, for integration tests and tools.

[![NuGet](https://img.shields.io/nuget/v/NetDock?logo=nuget&label=NuGet&color=004880)](https://www.nuget.org/packages/NetDock)
[![NuGet downloads](https://img.shields.io/nuget/dt/NetDock?logo=nuget&label=downloads&color=004880)](https://www.nuget.org/packages/NetDock)
[![Build](https://img.shields.io/github/actions/workflow/status/Qyperion/NetDock/verify.yml?branch=main&logo=githubactions&logoColor=white&label=build)](https://github.com/Qyperion/NetDock/actions/workflows/verify.yml?query=branch%3Amain)
[![Code quality](https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fapp.codacy.com%2Fapi%2Fv3%2Fanalysis%2Forganizations%2Fgh%2FQyperion%2Frepositories%2FNetDock&query=%24.data.gradeLetter&logo=codacy&label=code%20quality)](https://app.codacy.com/gh/Qyperion/NetDock/dashboard)
[![Test coverage](https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fapp.codacy.com%2Fapi%2Fv3%2Fanalysis%2Forganizations%2Fgh%2FQyperion%2Frepositories%2FNetDock&query=%24.data.coverage.coveragePercentage&suffix=%25&logo=codacy&label=coverage&color=2f9e44)](https://app.codacy.com/gh/Qyperion/NetDock/coverage)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

[![.NET 10 and newer](https://img.shields.io/badge/.NET-10%2B-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Docker Engine 23 and newer](https://img.shields.io/badge/Docker%20Engine-23%2B-2496ED?logo=docker&logoColor=white)](#requirements)
[![Runs on Windows, Linux and macOS](https://img.shields.io/badge/runs%20on-Windows%20%C2%B7%20Linux%20%C2%B7%20macOS-0b6fe0)](#requirements)
[![More than 1,500 tests](https://img.shields.io/badge/tests-1%2C500%2B-2f9e44)](#tests)
[![Ready for Native AOT](https://img.shields.io/badge/Native%20AOT-ready-2f9e44)](#features)
[![No dependencies](https://img.shields.io/badge/dependencies-none-2f9e44)](https://www.nuget.org/packages/NetDock#dependencies-body-tab)

[Quick start](#quick-start) ·
[Examples](#examples) ·
[Features](#features) ·
[Comparison with FluentDocker](#comparison-with-fluentdocker) ·
[Documentation](#documentation) ·
[Changelog](CHANGELOG.md)

</div>

NetDock starts containers, waits until they are ready and removes them at the end. It is made for integration tests,
above all for those that restart their containers and need the reason when one fails.

- **Waiting** for a line of the log, HTTP, a port, a command, a health check or a condition of your own
- **Failures with a reason:** if a container stops, the wait fails at once, with the exit code and the end of the log
- **Restarts** in the middle of a test and, if you want, reuse of a slow container in the next test run
- **Compose files:** every start is a Compose project of its own, and every service a container like any other
- **Images** that are pulled when they are missing, or built with BuildKit and its secrets
- **Files, commands, logs, ports, networks and volumes**, and JSON for other container settings
- **Test fixtures** with one base class for xUnit, NUnit and MSTest
- **The same engine as the `docker` command:** from `DOCKER_HOST` or the Docker context, also with TLS
- **No dependencies**, no helper containers, and support for Native AOT

This is what a test shows when a container fails. Here a service misses its connection string:

```text
Container 'orders-api' stopped with exit code 139 before it could become healthy. The wait took 0.535 s.
State: Exited, exit code 139, health check Unhealthy
End of its log:
Unhandled exception. System.InvalidOperationException: The connection string 'Orders' is missing.
   at Program.<Main>$(String[] args) in /src/Orders.Api/Program.cs:line 2
```

NetDock calls the Docker Engine API directly. Only image pulls, image builds and Compose files go through the `docker`
command: it already has your registry logins, and it brings BuildKit and `.dockerignore`.

## Quick start

You need .NET 10 or newer, a running Docker with Linux containers, and the `docker` command, which pulls the image.

```shell
dotnet add package NetDock
```

This is a complete `Program.cs`:

<!-- snippet: Readme -->
```csharp
using NetDock;
using NetDock.Containers;

await using var docker = await DockerEngine.ConnectAsync();
await using var redis = await docker.CreateContainerAsync(new ContainerOptions
{
    Image = "redis:alpine",
    Ports = [new PortBinding(6379)],
});

await redis.StartAsync();
await redis.WaitForLogAsync("Ready to accept connections");

var endpoint = await redis.GetHostEndpointAsync(6379);
Console.WriteLine($"Redis listens on {endpoint}. Press Enter to remove it.");
Console.ReadLine();
```

If the engine does not have the image, it is pulled first. The container is removed when the program ends by itself,
also after an exception, but not after Ctrl+C.

[Getting started](docs/getting-started.md) puts a container into a test project.

## Requirements

- .NET 10 or newer
- Docker Engine 23 or newer with Linux containers: the engine itself on Linux, Docker Desktop 4.21 or newer on Windows,
  and for example Docker Desktop or Colima on macOS
- the `docker` command in `PATH` for pulling and building images and for Compose files, with its plugins `buildx` for
  builds and `compose` 2.19 or newer for Compose files

## Examples

`docker` is the connection from the quick start. The types are in `NetDock` and its namespaces `Containers`, `Images`,
`Compose`, `Logs`, `Networks`, `Testing` and `Volumes`.

<details>
<summary><b>A container for a test class</b></summary>

<!-- snippet: GettingStarted.Fixture -->
```csharp
using NetDock;
using NetDock.Containers;
using NetDock.Testing;

public sealed class RedisFixture : DockerFixture, IAsyncLifetime
{
    public string Address { get; private set; } = "";

    protected override async Task StartAsync(DockerEngine docker)
    {
        var redis = Own(await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Ports = [new PortBinding(6379)],
        }));

        await redis.StartAsync();
        await redis.WaitForLogAsync("Ready to accept connections");
        var endpoint = await redis.GetHostEndpointAsync(6379);
        Address = endpoint.ToString();
    }
}
```

<!-- snippet: GettingStarted.Tests -->
```csharp
public sealed class OrderCacheTests(RedisFixture redis) : IClassFixture<RedisFixture>
{
    [Fact]
    public async Task GetAsync_SavedOrder_ReturnsItsState()
    {
        var cache = new OrderCache(redis.Address);
        await cache.SetAsync("42", "paid");

        Assert.Equal("paid", await cache.GetAsync("42"));
    }
}
```

This is for xUnit v3, and `OrderCache` stands for the class that you test. [Getting started](docs/getting-started.md)
explains the fixture, and shows the same for xUnit v2, NUnit and MSTest.

</details>

<details>
<summary><b>Options of a container</b></summary>

<!-- snippet: Containers.Options -->
```csharp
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
```

Environment variables, arguments and labels reach the container exactly as they are in C#. No shell reads them, so
nothing needs quotes or escaping. A port is open to other machines, too, unless its
[`HostAddress`](docs/containers.md#ports) is `IPAddress.Loopback`.

</details>

<details>
<summary><b>Waiting until a container is ready</b></summary>

<!-- snippet: Readiness.Http -->
```csharp
await api.WaitForHttpAsync(8080, isReady: status => status is HttpStatusCode.OK or HttpStatusCode.Redirect);
```

A wait gives up after one minute, unless you give it another time. [Readiness](docs/readiness.md) has all waits, and
says what to wait for with PostgreSQL, SQL Server and other images.

</details>

<details>
<summary><b>Starting a container again</b></summary>

<!-- snippet: Containers.StartAgain -->
```csharp
await redis.KillAsync();
await redis.StartAsync();
await redis.WaitForLogAsync("Ready to accept connections");
var endpoint = await redis.GetHostEndpointAsync(6379);
```

The container keeps what it wrote to its own file system, but `Tmpfs` is empty. A host port that Docker chooses is a new
one after every start, so ask for it again.

</details>

<details>
<summary><b>Files, commands and logs</b></summary>

A configuration can be in the container before its first start:

<!-- snippet: Containers.CopyIn -->
```csharp
await using var redis = await docker.CreateContainerAsync(new ContainerOptions
{
    Image = "redis:alpine",
    Command = ["redis-server", "/etc/redis/redis.conf"],
});
await redis.WriteFileAsync("/etc/redis/redis.conf", "maxmemory 64mb\n");
await redis.CopyToAsync("testdata/dump.rdb", "/data/dump.rdb");
await redis.StartAsync();
```

The result of a command has its exit code, its output and its errors:

<!-- snippet: Containers.Execute -->
```csharp
var result = await redis.ExecuteAsync(["redis-cli", "set", "greeting", "it's \"quoted\""]);
Console.WriteLine(result.EnsureSuccess().Output);
```

The log comes line by line, here until the container stops:

<!-- snippet: Containers.Log -->
```csharp
await foreach (var line in redis.ReadLogsAsync(new LogOptions { Follow = true }, cancellationToken))
    Console.WriteLine($"{line.Source}: {line.Text}");
```

</details>

<details>
<summary><b>Compose files</b></summary>

<!-- snippet: Compose.Start -->
```csharp
await using var orders = await docker.StartComposeProjectAsync(new ComposeOptions
{
    Files = [Path.Combine(repository, "compose.yaml"), Path.Combine(repository, "compose.tests.yaml")],
    SecretEnvironment = { ["DB_PASSWORD"] = password },
});

var api = await orders.GetContainerAsync("api");
var endpoint = await api.WaitForHttpAsync(8080, "/health");
```

`GetContainerAsync` gives the container of a service, with all the methods that other containers have. Disposing the
project removes what Compose has created for it.

</details>

<details>
<summary><b>Building an image</b></summary>

<!-- snippet: Images.Build -->
```csharp
var image = await docker.BuildImageAsync(new ImageBuildOptions
{
    Tag = "orders-api:test",
    ContextPath = solutionDirectory,
    Dockerfile = "src/Orders.Api/Dockerfile",
    Arguments = { ["CONFIGURATION"] = "Release" },
    Secrets = { ["feed-token"] = feedToken },
});

await using var api = await docker.CreateContainerAsync(new ContainerOptions
{
    Image = image.Id,
    Ports = [new PortBinding(8080)],
});
```

The container gets the id of the image and not its tag, because another build can take the tag. The image stays, unless
you write `await using var image` or call `RemoveAsync`. How the Dockerfile reads the secret is in
[images](docs/images.md#secrets).

</details>

## Features

**[Containers](docs/containers.md)**

- Create, start, stop, kill, pause, start again and remove containers, also ones that your code has not created.
- Options for environment variables, entrypoint, command, user, working directory, ports, a network with aliases, bind
  mounts, named volumes, `tmpfs`, ulimits and labels. `ConfigureRequest` changes the JSON of the request for settings
  without an option, such as a restart policy, a health check or a memory limit.
- TCP and UDP ports, on a host port that Docker chooses or on a fixed one, for all addresses of the host or for one.
  `GetHostEndpointAsync` tells where to connect, also when the engine is on another machine.
- Copy files and directories into a container and out of it, also before its first start and with an engine on another
  machine.
- Run commands in a container, also as another user or in another directory. The result has the exit code, the standard
  output and the standard error.
- Read the log as an asynchronous stream of lines: all of it, only the last ones, or followed until the container stops.
- Keep a slow server running for the next test run, which finds it again if its settings and its image are still the
  same.

**[Readiness](docs/readiness.md)**

- Wait for a line of the log, an HTTP status, a port on which a process listens (the image needs `cat` for that), a
  command that succeeds, the health check, the container to stop, or a condition of your own.
- The waits are methods of the container and work again after every start. Only what has happened since the last start
  counts.
- If the container stops before it is ready, the wait fails at once and does not use up its time. The exception has the
  exit code, the last failed attempt and the end of the log. It also says that the memory was used up, if the engine has
  noticed that.

**[Compose files](docs/compose.md)**

- Start all or some services of Compose files as a project with a name of its own, next to what a developer has started
  from the same files. A fixed host port or container name in the files prevents that, and a volume with a fixed name or
  a mounted directory is shared with the developer; [a second file](docs/compose.md#the-name-of-the-project) can reset
  them.
- Every service is a container with all of the methods above. Disposing the project removes everything that Compose has
  created for it, except an image to which the files give a name.
- If a start fails, the exception has the end of the log of every container that has failed.

**[Images](docs/images.md), [networks](docs/containers.md#networks) and [volumes](docs/containers.md#volumes)**

- Pull a missing image, once for all containers that one connection creates at the same time.
- Build an image with `docker build`, or only one stage of the Dockerfile, and remove it again. Secrets of the build
  stay out of the image, the command line and the log.
- Create a network or a volume, or use one that exists already under this name. Disposing removes only what your code
  has created.

**[Test fixtures](docs/getting-started.md#one-container-for-many-tests)**

- A base class for what many tests share. It works with xUnit v3, NUnit and MSTest without a package for each; xUnit v2
  needs two more lines of code. It removes everything that you gave to `Own`, also when the start fails.

**[Connection](docs/connecting.md)**

- Uses the engine that the `docker` command uses: it reads `DOCKER_HOST`, `DOCKER_CONTEXT` and the current Docker
  context.
- Named pipes, Unix sockets and TCP, also with TLS and a client certificate.
- A callback gets a line for every request and every `docker` command, with its outcome and the time that it took.

**[Cleaning up](docs/containers.md#removing)**

- Disposing a container from `CreateContainerAsync` removes it together with its anonymous volumes; one from
  `GetOrCreateContainerAsync` stays for the next run.
- Disposing does not throw when something cannot be removed: a callback gets the failure. Only a test fixture throws.
- Containers can be found and removed by a label or a network, for example those that a killed test run has left.

**The package**

- No dependencies. All calls are asynchronous and, except for those that test frameworks and `await using` make, take a
  cancellation token.
- Nullable annotations and XML documentation. Ready for trimming and Native AOT.

## Comparison with FluentDocker

NetDock was written to replace [FluentDocker](https://github.com/mariotoffia/FluentDocker) in integration tests. NetDock
takes options, and FluentDocker has a fluent builder. NetDock does more when you wait for containers, restart them or
ask why one failed. FluentDocker covers more of Docker, and also Podman. It has two drivers for Docker: one runs the
`docker` command, the other calls the Engine API.

✅ yes · ⚠️ with a limit · ❌ no

### Features

| | NetDock | FluentDocker 3.1.0 |
|---|---|---|
| **In both:** containers, ports, networks, volumes, files, commands, logs, image builds, Compose files, TLS, fixtures for xUnit v3, NUnit and MSTest | ✅ | ✅ |
| A wait that fails as soon as the container stops, with the exit code and the end of the log | ✅ | ❌ most use up their time, and none shows the exit code or the log |
| After a restart, a wait that ignores the old lines of the log | ✅ | ❌ an old line ends it at once |
| A wait until a process listens on a port | ⚠️ if the image has `cat` | ❌ `WaitForPort()` returns as soon as Docker has opened the host port |
| A wait until a command succeeds | ✅ | ⚠️ with a condition of your own |
| Every service of a Compose file with all of these waits | ✅ | ⚠️ the builder waits only for the health checks of all services |
| Starting a Compose file that a developer already runs, if it has [no fixed ports or names and mounts no directories](docs/compose.md#the-name-of-the-project) | ✅ | ⚠️ with `WithProjectName()`; without it, the test takes over the containers of the developer |
| A container that stays for the next test run, and is used again only if its settings and its image are still the same | ✅ | ⚠️ used again even if they differ |
| Copying files into a container before its first start | ✅ | ⚠️ with `IHostService`, not with the builder |
| Secrets for an image build, which stay out of the image, the command line and the log | ✅ | ❌ |
| Container settings for which the library has no option, such as sysctls or `--init` | ✅ [as JSON](docs/containers.md#settings-without-an-option) | ⚠️ only in Compose files |
| The address of a published port when the engine is on another machine | ✅ | ❌ `127.0.0.1`, or none with the Engine API |
| A log line for every request and every `docker` command | ✅ | ❌ only for failures |
| Native AOT | ✅ | ❌ compiles, but parts of it fail |
| No dependencies | ✅ | ❌ two packages |
| Podman, Swarm, Windows containers, SSH, .NET 8 | ❌ | ✅ |
| Signing in to a registry, pushing and tagging images, Dockerfiles written in C# | ❌ | ✅ |
| Statistics and events of a container, subnets, scaling Compose services | ❌ | ✅ |

[Coming from FluentDocker](docs/from-fluentdocker.md) shows what replaces what, what works differently and what is
missing.

### Behavior

Each scenario ran several times in December 2026, on Windows with Docker Desktop and Engine 29.10. FluentDocker was used
through its builder, as its documentation shows, and NetDock as in `docs`.

| Scenario | NetDock | FluentDocker, `docker` command | FluentDocker, Engine API |
|---|---|---|---|
| 21 settings of a container, such as `tmpfs`, entrypoint and capabilities | ✅ all arrive | ❌ 11 [do not arrive](https://github.com/mariotoffia/FluentDocker/blob/4e805914a8756420913ab4b824756815eaed9e70/FluentDocker/Drivers/Docker/Cli/Components/DockerCliContainerDriver.cs#L23-L128), without an error | ✅ all arrive |
| 27 values with spaces, quotes, `$` and backslashes | ✅ unchanged | ❌ 7 change: `Server=.\SQLEXPRESS;…` gets two backslashes | ✅ unchanged |
| Connecting on Windows without an address, pulling a missing image automatically, getting the host port of a container | ✅ | ✅ | ❌ none of the three works |
| Running a command that fails in a container | ✅ exit code and standard error | ⚠️ `ExecuteAsync` does not report the failure | ⚠️ the same |
| Creating a network, or using the one with this name | ✅ | ❌ fails if it exists | ⚠️ `RemoveOnDispose()` replaces it |
| Creating a network, a volume and a container, then disposing them | ✅ nothing is left | ⚠️ only with `RemoveOnDispose()` and a builder of its own for the container | ⚠️ the same |
| Looking up a container, then disposing the object | ✅ the container stays | ❌ one from `GetContainersAsync` is removed | ❌ the same |
| Anonymous volumes of a removed container | ✅ are removed | ⚠️ stay, unless `DeleteVolumeOnDispose()` is set | ⚠️ the same |
| Building with a Dockerfile in a subdirectory, while the current directory is not the build context | ✅ | ❌ fails, or builds a Dockerfile of the current directory | ✅ |
| Building with `.dockerignore` and BuildKit | ✅ | ✅ | ❌ |
| Disposing a running container | ⚠️ kills it, unless you call `StopAsync` first | ✅ stops it first | ✅ stops it first |
| Getting the host port after a restart, when your code has neither waited for the container nor asked for a port before | ⚠️ takes [up to ten seconds](docs/containers.md#starting-again) with Docker Desktop | ✅ at once | ❌ never |
| Starting and removing eight containers at the same time | 1.7 s | 2.0 s | 1.7 s |

<details>
<summary><b>What FluentDocker can do in another way</b></summary>

- `IContainerDriver.RunAsync` passes all of the settings and a platform to the `docker` command, with the network as
  `NetworkMode`.
- `IContainerDriver.ExecAsync` gives the exit code and the standard error of a command.
- A condition of your own in `Wait` can run a command, or check whether the container still runs. If a wait fails in
  `OnAfterReady` of a `ContainerResource`, its `Diagnostics` have the log and the exit code.
- `IStreamDriver.StreamLogsAsync` can leave out the log of earlier runs. With the `docker` command it also leaves out
  the standard error, where PostgreSQL, for example, writes its log.
- The driver for the Engine API connects on Windows with the address `npipe://./docker_engine`. Your code has to pull a
  missing image with `IImageDriver.PullAsync`, which works for public images; `ForcePullImage()` pulls only the tag
  `latest`.
- A container from `ReuseIfExists()` stays with `KeepContainer()`, and keeps running with `KeepRunning()`.
- `IImageDriver.BuildAsync` takes the full path of a Dockerfile.
- Podman, SSH and Windows containers were not tried. By its source, the builder cannot create containers with Podman,
  but `IContainerDriver` can.

</details>

## Documentation

| Page | Content |
|---|---|
| [Getting started](docs/getting-started.md) | A container in a test project |
| [Connecting](docs/connecting.md) | Which engine is used and why, TLS, timeouts, the log, where published ports are, what is not supported |
| [Containers](docs/containers.md) | Options, ports, networks, volumes, files, starting again, pausing, commands, logs, removing |
| [Readiness](docs/readiness.md) | Waiting until a container works |
| [Compose files](docs/compose.md) | Starting the services of Compose files next to those of a developer |
| [Images](docs/images.md) | Pulling, building, secrets |
| [Errors](docs/errors.md) | Which exception means what, cancelling, failures while cleaning up |
| [Coming from FluentDocker](docs/from-fluentdocker.md) | What replaces what, and what works differently |

## Tests

- For every push to `main` and every pull request, the unit tests run on Windows, Linux and macOS, and the integration
  tests with a real engine on Linux, with an x64 and with an ARM64 processor.
- Every week, the integration tests also run on macOS with the newest engine, and on Linux with Docker Engine 23, there
  without the two that need a newer one.
- Before every release, they run with Docker Engine 23 again, and on Windows with Docker Desktop, there together with a
  stress test of 16 containers at a time, 320 in all.
- A small program installs the package, is compiled to native code with warnings as errors, and runs.
- The C# examples of NetDock in this document and in `docs` are compiled.

[Contributing](CONTRIBUTING.md) says how to report a bug and how to change the library, and [SECURITY.md](SECURITY.md)
how to report a vulnerability. [Testing](docs/maintaining/testing.md) and [release](docs/maintaining/release.md) are for
those who work on the library. The versions follow [Semantic Versioning](https://semver.org/), with
[a few exceptions](docs/maintaining/release.md#the-version).

## License

NetDock is licensed under the [MIT License](LICENSE).

Docker is a trademark of Docker, Inc. This library is not affiliated with Docker, Inc.
