# Errors

| Exception | Meaning |
|---|---|
| `DockerException` | Docker refused or did not answer, the `docker` command failed, or something is not there that the call needs, such as a published port or a health check |
| `ContainerNotReadyException` | The time of a [wait](readiness.md) was up, which `TimedOut` tells, or the container stopped or was never started. It is a `DockerException`, too |
| `ArgumentException` | An option or an argument can never work. Nothing was sent to Docker |
| `OperationCanceledException` | You cancelled the call. A timeout is a `DockerException` |
| `InvalidOperationException` | A [`DockerFixture`](getting-started.md#one-container-for-many-tests) is started a second time, or gets something to own after it has disposed everything |
| `AggregateException` | A `DockerFixture` could not dispose everything: see [below](#disposeasync-does-not-throw) |

The message of a `DockerException` says what failed and why, in the words of Docker. `StatusCode` is the HTTP status of
the engine's answer, for code that has to tell the reasons apart:

| `StatusCode` | Typical reason |
|---|---|
| `BadRequest` | Docker refuses an option, for example a path in `BindMounts` that does not exist on the machine of the engine, or a program in `Command` that the image does not have |
| `Forbidden` | A container still runs in the network that you remove |
| `NotFound` | The container, its network or a file in it does not exist, or a missing image is not pulled |
| `Conflict` | The name is taken, a container uses the volume or the image that you remove, the container for a command does not run or is paused, or another start has replaced the Compose project |
| `InternalServerError` | Most other failures, for example a host port that was given to another container |
| `OK` or another success | The library cannot read the answer, for example because another server listens at the address |
| null | The failure is not an answer of the engine: see below |

<!-- snippet: Errors.Catch -->
```csharp
try
{
    await api.StartAsync();
    await api.WaitForHttpAsync(8080, "/health");
}
catch (ContainerNotReadyException exception) when (exception.ExitCode is not null)
{
    Console.WriteLine($"The API ended with exit code {exception.ExitCode}.");
}
catch (DockerException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
{
    Console.WriteLine("The container or its network does not exist.");
}
```

Without a status, something other than an answer of the engine is the reason:

- No engine answers, `RequestTimeout` is over, the connection was disposed, the address of the engine is malformed or
  not supported, or a [certificate](connecting.md#tls) is missing, damaged or not accepted.
- The connection broke before the whole answer was there. The engine may have carried out the request all the same.
- The `docker` command or its `compose` plugin failed or is missing. `CreateContainerAsync` pulls a missing image with
  the command, so a wrong name of an image has no status either. An image gives `NotFound` only if it is not pulled:
  with `PullPolicy.Never`, or if `Image` is an id, as that of an image that you have built.
- The container does not publish the port, has no health check, no `cat` for `WaitForPortAsync` or no such program for
  `WaitForCommandAsync`, or did not get ready.
- A file cannot be read or written on this machine, or something is in its place, or the engine
  [does not reach it](containers.md#files) in the container.
- `EnsureSuccess` found an exit code other than zero.

`RemoveContainersAsync` tries to remove every container before it throws. If several fail, one exception names all of
the failures, and it has a status only if they have the same. It is the same with `RemoveAsync` of a
[Compose project](compose.md#what-is-removed).

## What is not an error

Starting a container that runs, stopping one that has stopped, pausing one that is paused and removing one that is gone
succeed: the container is in the state that you asked for. Starting a container that is gone or paused fails, and so
does pausing one that does not run.

## Cancelling

A cancelled call ends at once, but the engine may finish what it has begun. A cancelled creation can leave a network, a
volume or [a container behind](containers.md#cleaning-up-after-a-killed-run), and a command in a container keeps
running. A copy stops, but what is there by then stays, and the last file may lack its end. A build stops, but an image
that was already done stays. A pull stops, unless another call waits for the same image. A cancelled start of a Compose
project [removes what it has created](compose.md#when-a-start-fails) and ends only then, after a few seconds.

## DisposeAsync does not throw

An exception from `DisposeAsync` would hide the one that ended the test. If a container, a network, a volume, an image
or a part of a Compose project cannot be removed, the failure goes to `CleanupFailed` and to `Log`. What could not be
removed probably still exists:

<!-- snippet: Errors.CleanupFailed -->
```csharp
await using var docker = await DockerEngine.ConnectAsync(new DockerEngineOptions
{
    CleanupFailed = exception => Console.WriteLine($"Something may be left: {exception.Message}"),
});
```

The method that you give may run on several threads at the same time and must not throw. To get the exception instead,
call `RemoveAsync`.

A [`DockerFixture`](getting-started.md#one-container-for-many-tests) is different, so that nobody overlooks what stays:
its `DisposeAsync` throws an `AggregateException` with all of the failures. On the command line xUnit and NUnit show it
apart from the tests, and with MSTest the last test fails. A test explorer may show it at every test that shares the
fixture. Two frameworks need attention:

- xUnit v2 shows only the type of the exception. `dotnet test --logger "console;verbosity=normal"` shows the reason,
  too.
- NUnit can let the run pass all the same: with NUnit3TestAdapter 5.0.0, which the template of the .NET 10 SDK installs,
  and on Microsoft.Testing.Platform, where `dotnet test` may show nothing at all.

If you do not want the exception, give the options of the fixture a `CleanupFailed`. The failures then go there.
`DisposeAsync` still throws in two cases: when an object of your own throws, and when the start fails while
`DisposeAsync` waits for its end.
