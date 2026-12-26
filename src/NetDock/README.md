# NetDock

Runs Docker containers from .NET code, for integration tests and tools. It starts containers for a database, a broker,
your own image or the services of a Compose file, waits until they work and removes them at the end.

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

- **Waiting** for a line of the log, an HTTP status, a port, a command, the health check, the container to stop, or a
  condition of your own. If the container stops before it is ready, the wait fails at once, and the exception has the
  exit code and the end of the log.
- **Starting the same container again**, for example between two tests. The waits count only what has happened since the
  last start. A host port that Docker chooses is a new one then, so ask for it again.
- **A slow server can keep running for the next test run**, which finds it again if its settings and its image are still
  the same.
- **A base class for test fixtures** works with xUnit v3, NUnit and MSTest.
- **Files** can be copied into a container before it starts, and out of it when it has stopped.
- **Compose files** start as a project of their own, next to what a developer has started from them, unless a host port
  or a container name is fixed. A volume with a fixed name or a mounted directory is shared with the developer.
- **Images** can be built, also one stage of a Dockerfile, with secrets that stay out of the image and the log.
- **Networks, named volumes, commands and logs.** Settings without an option go directly into the request to the engine.
- **Cleaning up:** disposing a container from `CreateContainerAsync` removes it together with its anonymous volumes.
- **Passwords, arguments and paths** need no quoting, whatever characters are in them.

The library has no dependencies, is ready for Native AOT and connects to the engine that the `docker` command uses, also
with TLS. It needs .NET 10 or newer and Docker Engine 23 or newer with Linux containers, on Linux, on macOS or in Docker
Desktop (4.21 or newer) on Windows. Image pulls, image builds and Compose files also need the `docker` command in
`PATH`, with its plugins `buildx` for builds and `compose` 2.19 or newer for Compose files.

## Documentation

- [Getting started](https://github.com/Qyperion/NetDock/blob/main/docs/getting-started.md): a container in a test
  project
- [Connecting](https://github.com/Qyperion/NetDock/blob/main/docs/connecting.md): which engine is used and why, TLS, and
  what is not supported
- [Containers](https://github.com/Qyperion/NetDock/blob/main/docs/containers.md): options, ports, networks, volumes,
  files, starting again and cleaning up
- [Readiness](https://github.com/Qyperion/NetDock/blob/main/docs/readiness.md): waiting until a container works
- [Compose files](https://github.com/Qyperion/NetDock/blob/main/docs/compose.md): starting their services
- [Images](https://github.com/Qyperion/NetDock/blob/main/docs/images.md): pulling and building, also with secrets
- [Errors](https://github.com/Qyperion/NetDock/blob/main/docs/errors.md): which exception means what
- [Coming from FluentDocker](https://github.com/Qyperion/NetDock/blob/main/docs/from-fluentdocker.md): what replaces what
- [Comparison with FluentDocker](https://github.com/Qyperion/NetDock/blob/main/README.md#comparison-with-fluentdocker)

Licensed under MIT. Docker is a trademark of Docker, Inc. This library is not affiliated with Docker, Inc.
