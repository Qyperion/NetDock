# Readiness

`StartAsync` returns when the process in the container runs. Most servers need longer until they answer. One of these
methods waits for that:

| Method | Waits until |
|---|---|
| `WaitForLogAsync` | a line of the log contains a text, or your code recognizes it |
| `WaitForHttpAsync` | a published port answers an HTTP request |
| `WaitForPortAsync` | a process in the container listens on a port |
| `WaitForCommandAsync` | a command in the container succeeds |
| `WaitForHealthyAsync` | the health check of the container passes |
| `WaitUntilAsync` | a check of your own returns true |
| `WaitForExitAsync` | the container stops, for example because its job is done |

What to wait for with some well-known images, at the first start and when the same container starts again:

| Image | Wait for |
|---|---|
| `postgres` | [the command](#a-command-in-the-container) `pg_isready --host localhost` |
| `mysql`, `mariadb`, `mongo` | [the port](#a-port) 3306 or 27017 |
| `mcr.microsoft.com/mssql/server` | [a connection](#a-check-of-your-own) |
| `redis` | [the line](#a-line-of-the-log) `Ready to accept connections` |
| `rabbitmq` | [the line](#a-line-of-the-log) `Server startup complete` |
| `quay.io/keycloak/keycloak` with `KC_HEALTH_ENABLED=true` | [HTTP](#http) on port 9000, path `/health/ready` |

The images in the first two rows start a temporary server when there is no data yet, `mongo` only to create a user or to
run scripts. It writes the same lines to the log as the real one, but nobody outside the container reaches it.

## What they have in common

- They do not start the container. If it was never started, they fail at once.
- Only the last start counts. A line that the log has from before a restart does not end the wait.
- A container that stops ends the wait at once, even if a restart policy starts it again.
- They wait for one minute, unless `DockerEngineOptions.ReadinessTimeout` or the argument `timeout` says otherwise.
  `Timeout.InfiniteTimeSpan` means no limit.

When the time is up, or the container stops too early or was never started, the wait throws a
`ContainerNotReadyException`. `TimedOut` tells whether the time was up, and `ExitCode` is that of a container that
stopped. The message has the end of the log and, if there are any, the last failed attempt and the output of the last
health check:

```text
Container 'orders-cache' stopped with exit code 1 before it could write 'Ready to accept connections' to its log. The wait took 0.142 s.
State: Exited, exit code 1
End of its log:
Starting Redis Server

*** FATAL CONFIG FILE ERROR (Redis 8.12.2) ***
Reading the configuration file, at line 2
>>> 'maxmemory "a lot"'
argument must be a memory value
```

When a container has used up its memory, the line with its state is for example
`State: Exited, exit code 137, a process was killed because the memory was used up`. The end is missing if the engine
did not notice the reason, or if a restart policy has already started the container again.

What waiting cannot repair, such as a port that is not published or a missing health check, is a plain
`DockerException`.

## A line of the log

The text is a part of the line, with the same case, on standard output or standard error. `WaitForLogAsync` returns the
whole line, for example to read a generated password from it.

Choose a line that the server writes only when it is ready. The PostgreSQL image, for example, writes
`database system is ready to accept connections` twice when it starts without data and once when it starts again, so
there wait for [a command](#a-command-in-the-container). If one text is not enough, give a method that looks at each
line:

<!-- snippet: Readiness.Log -->
```csharp
var members = 0;
await cluster.WaitForLogAsync(line => line.Text.EndsWith("joined the cluster") && ++members == 3);
```

The method gets every line since the last start once, in the order of the log. Only one case is different: when a run
ends in the middle of a line and the next run continues it, the method gets this line again, now as a whole. An
exception from the method ends the wait and reaches you.

## HTTP

A status from 200 to 299 means ready. Redirects are not followed, so a page that sends everybody to a sign-in is ready
only if you say so:

<!-- snippet: Readiness.Http -->
```csharp
await api.WaitForHttpAsync(8080, isReady: status => status is HttpStatusCode.OK or HttpStatusCode.Redirect);
```

`_ => true` accepts every answer. An exception from `isReady` ends the wait and reaches you.

The port has to be a TCP port in `Ports`. The request goes over HTTP, not HTTPS, to the address that
`GetHostEndpointAsync` tells, and `WaitForHttpAsync` returns this address. Each attempt has five seconds. A page that
always needs longer never counts as ready, unless you raise `DockerEngineOptions.HttpAttemptTimeout`.

## A port

<!-- snippet: Readiness.Port -->
```csharp
await mongo.WaitForPortAsync(27017);
```

The number is that of the port in the container. It needs no `Ports`, so this also works in an internal network.

The method does not connect, because that would prove nothing: Docker itself accepts connections to a published port as
soon as the container runs, even if nothing listens in it. Instead, each attempt runs `cat` in the container to see
which ports are open. An image without `cat`, for example a distroless one, fails the wait at once.

A port that is open only on a loopback address, such as `127.0.0.1`, does not count, because neither the host nor
another container can reach it. If your server listens only there, the message of the failed wait says so. Let it listen
on `0.0.0.0` instead. The rule also helps with images that start a temporary server first. The MongoDB image does that
to create the user of `MONGO_INITDB_ROOT_USERNAME`: the temporary server writes `Waiting for connections` to the log, as
the real one does later, but it listens only on `127.0.0.1`.

That a process listens on the port does not mean that the server works. SQL Server, for example, listens about three
seconds before it accepts the password of `sa`. If your server writes a line to its log when it is ready, or answers an
HTTP request only then, wait for that instead.

With the network `host` or `container:<id>` the container shares the ports of the machine or of the other container. The
ports of other programs there count, too. A port on a loopback address still does not count, although programs there can
reach it. A server that listens on `::` only for IPv6 counts as well, although Docker networks normally have only IPv4:
Linux does not show the difference.

## A command in the container

Many images have a program that tells whether their server works:

<!-- snippet: Readiness.Command -->
```csharp
await postgres.WaitForCommandAsync(["pg_isready", "--host", "localhost"]);
```

The command runs again and again, with short pauses, until its exit code is zero. `WaitForCommandAsync` returns the
result of this last attempt, with what the command has printed. If the wait fails, the message has the exit code and the
output of the last attempt, but not the arguments, because they can be secrets. An attempt that was killed together with
the container does not count. A program that the container does not have fails the wait at once.

A command that hangs is not started again, and the message says nothing about it. If yours can hang, give it a limit,
for example with the program `timeout`, which most images have: `["timeout", "5", "my-check"]`.

Without `--host localhost` this command would also find the temporary server with which the image creates the database:
it listens only on a socket file. For PostgreSQL the port alone is not enough. It is open before the server accepts
connections, and after `KillAsync` the server first repairs its files.

## Health checks

`WaitForHealthyAsync` uses the health check of the image or one from
[`ConfigureRequest`](containers.md#settings-without-an-option). A container without a health check fails the wait at
once. An unhealthy one does not, because a later check can still pass. When the time is up, the message has what the
last check printed, for example `Last health check, exit code 1: no database at db:5432`.

## A check of your own

For a database the best check is a connection. Here `connection` is a `SqlConnection`:

<!-- snippet: Readiness.Check -->
```csharp
var endpoint = await sql.GetHostEndpointAsync(1433);
connection.ConnectionString =
    $"Server={endpoint.Host},{endpoint.Port};User Id=sa;Password={password};TrustServerCertificate=true;Pooling=false";
await sql.WaitUntilAsync(async cancellationToken =>
{
    await connection.OpenAsync(cancellationToken);
    return true;
});
```

SQL Server wants a comma before the port, and not the colon that `endpoint` has as text. `Pooling=false` matters here:
after a failed attempt the pool of `SqlConnection` answers the next ones with the same exception, for five seconds at
first and later for up to a minute, so the wait would notice a ready server late or never. The connection string of your
tests does not need it.

The check runs again and again, with short pauses, until it returns true. An exception only means that this attempt has
failed, unlike one from `isReady`. If the wait fails in the end, the exception of the last attempt is in the message and
in `InnerException`.

## Containers that end by themselves

`WaitForExitAsync` is for a container that does one job, for example a migration. It gives up after a minute, like every
wait, so a job that may take longer needs a time of its own. A job that fails is not an exception here, so look at the
exit code:

<!-- snippet: Readiness.Exit -->
```csharp
await migration.StartAsync();
var exitCode = await migration.WaitForExitAsync(TimeSpan.FromMinutes(5));
Assert.Equal(0, exitCode);
```

## Several containers

Containers that do not need each other can start at the same time:

<!-- snippet: Readiness.Parallel -->
```csharp
await Task.WhenAll(redis.StartAsync(), api.StartAsync());
await Task.WhenAll(
    redis.WaitForLogAsync("Ready to accept connections"),
    api.WaitForHttpAsync(8080, "/health"));
```

If one needs another, wait for that one first. The library knows nothing about such an order. A
[Compose file](compose.md) can describe one.
