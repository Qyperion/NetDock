# Getting started

This page puts a container into a test project with xUnit, NUnit or MSTest. The [README](../README.md) has an example
for a console application.

You need .NET 10 or newer and a running Docker with Linux containers. `docker run --rm alpine echo works` shows whether
you have access to it.

`dotnet new nunit` and `dotnet new mstest` create a test project. For xUnit v3 it is
`dotnet new xunit --xunit-version v3` with the .NET 11 SDK, and with an older one `dotnet new xunit3` after
`dotnet new install xunit.v3.templates`. Then add the library to it:

```shell
dotnet add package NetDock
```

## One container for many tests

A container takes a second or more until it works, so tests share it. `DockerFixture` is a base class for that, and it
works with every test framework. For NUnit, MSTest and Reqnroll leave out `IAsyncLifetime`, and for xUnit v2 add
[two lines](#xunit). This is the fixture for xUnit v3:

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

What happens in `StartAsync`:

1. `docker` is the connection to the engine that the `docker` command uses ([connecting](connecting.md)).
2. `CreateContainerAsync` creates the container and leaves it stopped. An image that the engine does not have is pulled
   first.
3. With `Own` the fixture removes the container after the last test, and also if something in `StartAsync` fails. It
   takes everything that the library creates, and other objects with a `DisposeAsync`. The last one is disposed first,
   so create a network before its containers.
4. `redis.StartAsync` returns as soon as the process runs. Redis does not answer yet.
5. `WaitForLogAsync` waits for the line with which Redis says that it is ready ([readiness](readiness.md)).
6. `GetHostEndpointAsync` tells to which host and port to connect, for example `localhost:32768`. `PortBinding(6379)`
   names only the port in the container, and Docker chooses a free one on the host for it, so several runs can share one
   machine.

To start several containers at the same time, write a method that creates one, gives it to `Own` at once and starts it,
and await the calls with `Task.WhenAll`. It waits for all of them, also when one fails, and only then does the fixture
remove the containers. Without `Own` in that method you would get none of them when one call fails, and they would stay.

If something cannot be removed at the end, the fixture [throws](errors.md#disposeasync-does-not-throw).

Its constructor takes the [`DockerEngineOptions`](connecting.md#options), for example with
`Log = Console.Error.WriteLine` to see every request. NUnit does not show what a fixture writes with
`Console.WriteLine`, and xUnit v2 shows both only with `dotnet test --logger "console;verbosity=normal"`.

### xUnit

xUnit calls the two methods of `IAsyncLifetime`, which the fixture has from its base class. A test class that implements
`IClassFixture<RedisFixture>` gets the fixture in its constructor. Here `OrderCache` is the class that is tested:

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

This way every test class has a container of its own, and xUnit runs the classes at the same time. So leave `Name` out
of the options: only one container can have it. With `[assembly: AssemblyFixture(typeof(RedisFixture))]` in place of
`: IClassFixture<RedisFixture>` all test classes of the project share one container.

Give the calls in `StartAsync` the token `TestContext.Current.CancellationToken` if Ctrl+C is to stop a slow start at
once.

`dotnet new xunit` without `--xunit-version v3` creates a project for xUnit v2. There the fixture needs two lines more,
because the methods of `IAsyncLifetime` return `Task`:
`Task IAsyncLifetime.InitializeAsync() => InitializeAsync().AsTask();` and the same for `DisposeAsync`. xUnit v2 has no
`AssemblyFixture`. Instead, classes with the same `[Collection]` share one container through
`ICollectionFixture<RedisFixture>`, and they run one after the other.

### NUnit

A class with `[SetUpFixture]` calls the two methods of the fixture. The tests take `SharedContainers.Redis.Address`:

<!-- snippet: GettingStarted.NUnit -->
```csharp
using NUnit.Framework;

[SetUpFixture]
public sealed class SharedContainers
{
    public static RedisFixture Redis { get; } = new();

    [OneTimeSetUp]
    public ValueTask StartAsync() => Redis.InitializeAsync();

    [OneTimeTearDown]
    public ValueTask RemoveAsync() => Redis.DisposeAsync();
}
```

Outside of any namespace this is for the whole project, and in a namespace only for the tests there and below it. A
test class that wants a container of its own has the same two methods and a field that is not static.

### MSTest

<!-- snippet: GettingStarted.MSTest -->
```csharp
using Microsoft.VisualStudio.TestTools.UnitTesting;

[TestClass]
public static class SharedContainers
{
    public static RedisFixture Redis { get; } = new();

    [AssemblyInitialize]
    public static ValueTask StartAsync(TestContext _) => Redis.InitializeAsync();

    [AssemblyCleanup]
    public static ValueTask RemoveAsync() => Redis.DisposeAsync();
}
```

The tests take `SharedContainers.Redis.Address`. A test class that wants a container of its own has the two methods
itself, with `[ClassInitialize]` and `[ClassCleanup]`.

### Reqnroll

The methods are static, with `[BeforeTestRun]` and `[AfterTestRun]` in a class with `[Binding]`, for example
`public static ValueTask StartAsync() => Redis.InitializeAsync();`.

## On build machines

On GitHub Actions use an Ubuntu machine. The Docker of the Windows machines there runs only Windows containers, and
those with macOS have none.

## When a run is killed

Nobody calls `DisposeAsync` when you stop the debugger, when a CI job reaches its time limit or, in many test projects,
when you press Ctrl+C, and the container stays. Give all containers of the tests one label, and let the next run remove
what still has it:

<!-- snippet: GettingStarted.TestRun -->
```csharp
using NetDock;
using NetDock.Containers;

public static class TestRun
{
    private static readonly Lazy<Task<Dictionary<string, string>>> Labels = new(RemoveLeftoversAsync);

    public static Task<Dictionary<string, string>> GetLabelsAsync() => Labels.Value;

    private static async Task<Dictionary<string, string>> RemoveLeftoversAsync()
    {
        // The directory tells the runs of two checkouts on one machine apart.
        var labels = new Dictionary<string, string> { ["orders-tests"] = AppContext.BaseDirectory };
        await using var docker = await DockerEngine.ConnectAsync();
        await docker.RemoveContainersAsync(new ContainerFilter { Labels = labels });
        return labels;
    }
}
```

Every fixture creates its container with `Labels = await TestRun.GetLabelsAsync()`. The first one that asks removes what
is left, and the others wait for that. No container of this run has the label before that, so none of them is removed,
whichever fixture starts first.

A network or a named volume of the killed run stays as well, and its name is taken: `CreateNetworkAsync` and
`CreateVolumeAsync` then fail in every later run. In a fixture use `GetOrCreateNetworkAsync` and
`GetOrCreateVolumeAsync` instead. Such a volume still has its files:
[containers](containers.md#cleaning-up-after-a-killed-run) tells how to begin without them.

## Next

- [Containers](containers.md): environment variables, files, networks and starting the same container again
- [A container for several runs](containers.md#a-container-for-several-runs): for a server that starts slowly
- [Readiness](readiness.md): HTTP, health checks and checks of your own
- [Images](images.md): building the image that you want to test
- [Compose files](compose.md): starting the services of a `compose.yaml`
- [Errors](errors.md): what to catch
