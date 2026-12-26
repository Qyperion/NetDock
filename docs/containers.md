# Containers

`CreateContainerAsync` creates a container and leaves it stopped, `StartAsync` starts it, and disposing it removes it.
[Compose files](compose.md) can describe containers, too.

## Options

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

- **Values need no quoting.** Environment variables, arguments and labels reach the container exactly as they are in C#.
  No shell reads them, so `$HOME` in `Command` stays `$HOME`. If you want a shell, call one:
  `Command = ["sh", "-c", "echo $HOME"]`.
- **A taken name is an error.** With `ReplaceExisting` the container that has the name is removed first, even if it
  runs. That needs a `Name`: without one Docker chooses a new name for every container.
- **An empty string is an error, too**, in `Name`, `Network`, `User`, `WorkingDirectory` and `ContainerFilter.Network`.
  It may come from a variable that is not set. Null is the way to leave an option out.
- **A path in `BindMounts` has to exist.** Docker Desktop creates an empty directory in place of a missing Windows path,
  and the process then finds a directory where it expects a file. If the engine is on this machine, the library throws
  an `ArgumentException` before that happens. Engines on Linux refuse a missing path themselves. A relative path starts
  at the current directory, which in a test depends on the runner. An engine on another machine does not see the files
  of this one: [copy](#files) them instead.
- **`Tmpfs` is kept in memory** and is empty again after every stop. Every user in the container may write there, unless
  `uid`, `gid` and `mode` say otherwise. A path cannot be in `Tmpfs` and in `BindMounts` or [`Volumes`](#volumes).

One `ContainerOptions` can be the template for several containers. A copy made with `with` has dictionaries of its own,
so what you add to them changes neither the template nor another copy:

<!-- snippet: Containers.Template -->
```csharp
var template = new ContainerOptions { Image = "orders-api:test", Environment = { ["MODE"] = "test" } };
var second = template with { Name = "orders-2" };
second.Environment["PORT"] = "8082";
```

Inside of `with` itself C# does not allow `Environment = { … }`.

## Ports

`new PortBinding(6379)` publishes a port of the container on a free port of the host. Docker chooses another one at
every start, so call `GetHostEndpointAsync` after each `StartAsync` and build connection strings only then. The result
has a `Port` and the [right `Host`](connecting.md#where-published-ports-are) for it, and its text has both, for example
`localhost:32768`.

`new PortBinding(6379) { HostPort = 16379 }` always uses the port 16379, for programs that learn the address only once.
Two runs cannot do that at the same time: `StartAsync` fails when another container was given the same port.

Some servers tell their clients the address at which to reach them, for example Kafka or the members of a MongoDB
replica set. Give them one free port, the same inside and outside of the container:

<!-- snippet: Containers.SamePort -->
```csharp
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
```

Another program can take the port before the container has it, but that is rare.

Docker Desktop does not notice everybody who uses a port. When a Windows program has it, or a container for which Docker
chose it, the container can start all the same. Connections to `127.0.0.1` can then reach the other one, or no port is
open for the new container and `GetHostEndpointAsync` fails.

`new PortBinding(53) { Protocol = PortProtocol.Udp }` publishes a UDP port, and
`GetHostEndpointAsync(53, PortProtocol.Udp)` tells where. A port that the container uses for TCP and for UDP needs a
binding for each.

Ports are open on all network interfaces of the host, as with `docker run --publish`, so other machines can connect.
This keeps them on the machine of the engine:

<!-- snippet: Containers.Loopback -->
```csharp
var options = new ContainerOptions
{
    Image = "redis:alpine",
    Ports = [new PortBinding(6379) { HostAddress = IPAddress.Loopback }],
};
```

`GetHostEndpointAsync` then gives `127.0.0.1`. With `localhost` each connection would need about two seconds on Windows,
because the name stands for `::1` first, where nobody listens now. It is the same with `IPAddress.Any`, which opens the
port to other machines, but only for IPv4.

An internal network, which `docker network create --internal` makes, opens no ports on the host. `GetHostEndpointAsync`
fails there and says so, on Docker Desktop only after half a minute. `WaitForHttpAsync` cannot reach such a
container either, so wait for a line of the log or with `WaitForPortAsync`.

## Networks

In the default network of Docker, containers do not find each other by name. In a network of their own they do:

<!-- snippet: Containers.Network -->
```csharp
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
```

- Between containers the port is the one in the container, here `cache:6379`. That needs no `Ports`.
- Create the network before its containers, so that `await using` removes it after them. Docker does not remove a
  network in which a container still runs. The network then stays, and `DockerEngineOptions.CleanupFailed` gets the
  reason.
- `GetOrCreateNetworkAsync` also takes a network that exists already. Disposing the result removes the network only if
  this call created it.
- A wrong name in `Network` shows only when the container starts.

A container reaches a server on the machine of the engine, for example one that your test has started, at
`host.docker.internal`. Docker Desktop knows this name. For another engine, as on most build machines, add
`host.docker.internal:host-gateway` to [`ExtraHosts`](#settings-without-an-option), and let the server listen on all
addresses, for example on `http://0.0.0.0:5000`: from a container `localhost` of the machine cannot be reached there.

## Volumes

A named volume keeps its files when a container is removed, and the next container finds them:

<!-- snippet: Containers.Volume -->
```csharp
await using var data = await docker.CreateVolumeAsync("orders-data");
await using var redis = await docker.CreateContainerAsync(new ContainerOptions
{
    Image = "redis:alpine",
    Volumes = [new VolumeMount(data.Name, "/data")],
});
```

- Create the volume before its containers, so that `await using` removes it after them. Docker does not remove a volume
  that a container uses, running or not. The volume then stays, and `DockerEngineOptions.CleanupFailed` gets the reason.
- `GetOrCreateVolumeAsync` also takes a volume that exists already, with its files. Disposing the result removes the
  volume only if this call created it. When that happens while others still want to use it, their next container gets an
  empty volume of the same name, which then stays. So share a volume only as long as its creator is there.
- A wrong name in `Volumes` is no error: Docker creates a missing volume when it creates the container. That volume
  stays when the container is removed. `docker volume rm orders-data` removes it, or `RemoveAsync` of what
  `GetOrCreateVolumeAsync` returns.
- With `ReadOnly = true` in its `VolumeMount` a container can read the files, but not change them.

## Starting again

<!-- snippet: Containers.StartAgain -->
```csharp
await redis.KillAsync();
await redis.StartAsync();
await redis.WaitForLogAsync("Ready to accept connections");
var endpoint = await redis.GetHostEndpointAsync(6379);
```

The container keeps what it wrote to its own file system and to volumes. `Tmpfs` is empty, so a database with its data
directory there starts without data every time. A port that Docker chooses is a new one.

After a quick restart Docker Desktop goes on naming the old port for a moment, on a busy machine for a few seconds, and
the old port may even answer. `GetHostEndpointAsync` and `WaitForHttpAsync` wait for the new one. They know the old one
if your code waited for the container or asked for a port of it before the restart, over the same connection, and
started it again itself. Otherwise they wait until ten seconds have passed since the container stopped. Other tools,
such as `docker port`, do not wait.

## Stopping

`KillAsync` ends the process at once. `StopAsync` asks it to end and kills it after the time that you give. That time
can be longer than `DockerEngineOptions.RequestTimeout`, and with `Timeout.InfiniteTimeSpan` the process is never
killed. A process that ignores the request, such as `sleep`, uses all of the time.

Without a time the engine decides: normally ten seconds, but only three on Docker Desktop. Or the container does, if
[`ConfigureRequest`](#settings-without-an-option) gave it a `StopTimeout`. When that is longer than `RequestTimeout`,
two minutes by default, give the time to `StopAsync` as well. Otherwise the call fails before the container has stopped.

## Pausing

`PauseAsync` suspends all processes of a container until `UnpauseAsync`. So a test can find out what a client does when
its server is there and does not answer:

<!-- snippet: Containers.Pause -->
```csharp
var endpoint = await api.GetHostEndpointAsync(8080);
using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };

await api.PauseAsync();
await Assert.ThrowsAsync<TaskCanceledException>(() => client.GetAsync($"http://{endpoint}/orders"));
await api.UnpauseAsync();
```

- The client still gets a connection. It gets an answer only after `UnpauseAsync`, if it waits that long.
- Ask for the endpoint before the pause: Docker Desktop names no ports of a paused container.
- If other tests use the same container, call `UnpauseAsync` in a `finally`.
- A paused container can be stopped, killed and removed. `StopAsync` lets the process go on, so that it can end by
  itself. `StartAsync` and `ExecuteAsync` fail.
- A [wait](readiness.md) finds nothing new before `UnpauseAsync`: a paused container writes nothing to its log, and
  Docker reports it as unhealthy. When the time is up, the message says `State: Paused`.
- Docker Engine 23 can hang when a command or a health check starts in the container at the very moment of the pause. It
  then no longer answers requests for this container. `WaitForPortAsync` and `WaitForCommandAsync` run such commands, so
  do not pause while they wait, or right after they have failed or were cancelled. With Docker Engine 29 none of this
  was seen.

## Commands and logs

<!-- snippet: Containers.Execute -->
```csharp
var result = await redis.ExecuteAsync(["redis-cli", "set", "greeting", "it's \"quoted\""]);
Console.WriteLine(result.EnsureSuccess().Output);
```

An exit code other than zero is a result and not an exception, until you call `EnsureSuccess`. If Docker cannot run the
program, for example because there is none with this name, the exit code is 126 to 128 and `Output` has the reason. For
a script with Windows line endings (CRLF) newer engines give 255, and `Error` says `no such file or directory`.
Cancelling ends the waiting, but the command keeps running.

`Output` and `Error` are read as UTF-8. That damages binary output. So let a command such as `pg_dump --format=custom`
write to a file in the container, and get that with [`CopyFromAsync`](#files).

The command runs like the process of the container. `ExecuteOptions` gives it another user, another directory or more
environment variables. A user whom the container does not know is an exception on newer engines, and an exit code of 126
on older ones.

With Docker Engine 25 `ExecuteAsync` may never return if the command stops its own container, as `redis-cli shutdown`
does. The `docker` command has the same problem. Call `StopAsync` instead.

The SQL Server from [Options](#options) has a directory with scripts, but its image does not run them by itself. When it
[accepts connections](readiness.md#a-check-of-your-own), its own tool can do that. With `-b` a script that fails gives
an exit code other than zero:

<!-- snippet: Containers.ExecuteOptions -->
```csharp
var script = await sql.ExecuteAsync(
    ["/opt/mssql-tools18/bin/sqlcmd", "-C", "-b", "-U", "sa", "-i", "/scripts/orders.sql"],
    new ExecuteOptions { Environment = { ["SQLCMDPASSWORD"] = password } });
script.EnsureSuccess();
```

`ReadLogsAsync()` gives the lines that were written so far, over all starts. With `Follow` it goes on until the
container stops. If the container does not run, it ends at once, so begin after `StartAsync`. You still get the first
lines:

<!-- snippet: Containers.Log -->
```csharp
await foreach (var line in redis.ReadLogsAsync(new LogOptions { Follow = true }, cancellationToken))
    Console.WriteLine($"{line.Source}: {line.Text}");
```

## Files

Files can be copied whether the container runs, has stopped or was never started. So a configuration can be there before
the first start without a bind mount, also when the engine is on another machine:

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

In the other direction this saves, for example, the log files of a container that has stopped:

<!-- snippet: Containers.CopyOut -->
```csharp
await api.CopyFromAsync("/app/logs", Path.Combine(results, "api-logs"));
var report = await api.ReadFileAsync("/app/report.pdf");
```

- **Both paths name the file or the directory itself**, and never the directory into which it goes, unlike in
  `docker cp`. `CopyToAsync("app.conf", "/etc/app")` creates the file `/etc/app`, and throws if that is a directory. A
  relative path on this machine starts at the current directory.
- **Missing directories are created, and an existing file is replaced.** A directory is merged into an existing one,
  which keeps its owner, its permissions and its other files.
- **What is new in the container belongs to the root user**, no matter who owns it on this machine. From Linux and macOS
  it keeps its permissions. Windows has no such permissions, so from there everybody may read and run it (0755).
  `WriteFileAsync` lets everybody read the file and only the root user write it (0644), unless you give another mode. On
  the way out to Linux and macOS a file keeps its permissions, too, as far as the umask of your process allows, but not
  setuid and setgid.
- **On the way in a link is copied as what it leads to.** On the way out links, devices, pipes and sockets inside a
  directory are left out. `DockerEngineOptions.Log` names them, but not the sockets, about which Docker says nothing. A
  file that becomes shorter meanwhile, such as a log that is emptied, is an error.
- **A directory of this machine has to have only files, directories and links to them.** A pipe in it would hold up the
  copy until somebody writes to the pipe, and then the copy would fail. A file that changes its length while it is
  copied is an error, too, so do not copy a log to which a process is writing just then.
- **Windows does not allow every name**, for example `a:b`, and like macOS it treats two names that differ only in case
  as the same. `CopyFromAsync` throws then and names the file.
- **There is no time limit.** A cancellation token ends a copy, but what is there by then stays. As long as a copy goes
  on, the engine answers nothing else about the container. So `StopAsync`, the waits and the next copy have to wait,
  too, and fail if that takes longer than `DockerEngineOptions.RequestTimeout`.

Docker does not reach the whole file system. `Tmpfs`, `/proc`, `/sys` and `/dev`, with `/dev/shm`, are kept in memory.
`docker cp` puts a file under such a mount, where no process ever sees it, and reports success. The library throws. Copy
through another directory, and let a command in the running container do the rest, for example
`ExecuteAsync(["cp", "/tmp/seed.sql", "/mem/seed.sql"])`.

Docker makes `/etc/hosts`, `/etc/hostname` and `/etc/resolv.conf` anew at every start, so the library does not write
them either. [`ConfigureRequest`](#settings-without-an-option) can set `ExtraHosts`, `Hostname` and `Dns`.

Two things the library cannot know: what a process in the container has mounted itself, and that the driver of a volume
keeps it in memory (`type=tmpfs`). Such a volume loses what is copied while the container does not run.

## Containers that exist already

`ListContainersAsync` finds containers by their network and their labels, running or not, whoever created them.
`GetContainerAsync` takes the name or the id of one, or the 12 characters of the id that `docker ps` shows, and gives
the object with all the methods:

<!-- snippet: Containers.Existing -->
```csharp
foreach (var summary in await docker.ListContainersAsync(new ContainerFilter { Network = "orders-tests" }))
{
    var container = await docker.GetContainerAsync(summary.Id);
    await container.StopAsync();
}
```

Disposing such an object leaves the container alone. `RemoveAsync` removes it.

## A container for several runs

A database can take longer to start than all tests together. `GetOrCreateContainerAsync` keeps it running for the next
run:

<!-- snippet: Containers.Keep -->
```csharp
var sql = await docker.GetOrCreateContainerAsync(new ContainerOptions
{
    Image = "mcr.microsoft.com/mssql/server:2022-latest",
    Name = "orders-tests-sql",
    ReplaceExisting = true,
    Environment = { ["ACCEPT_EULA"] = "Y", ["MSSQL_SA_PASSWORD"] = "<Strong!Passw0rd>" },
    Ports = [new PortBinding(1433) { HostAddress = IPAddress.Loopback }],
});
await sql.StartAsync();
```

- **The first run creates the container, and the next ones find it by its `Name`**, also when two runs overlap. If it
  still runs, `StartAsync` changes nothing, and the [waits](readiness.md) succeed at once. Only a line of the log can be
  gone by then: Docker Desktop, for example, keeps the last 100 MB. A wait for it then uses up its time and fails.
- **It has to be the container that the options describe.** If one of them has changed, or if the name of the image
  leads to another image by now, the call fails and says what differs. With `ReplaceExisting` it removes the container
  and its data, except for [named volumes](#volumes), and creates a new one. `DockerEngineOptions.Log` gets the reason.
  A container that something else has created, for example `docker run`, is never the right one.
- **Two checkouts on one machine need two names.** With other settings, for example on another branch, one run would
  remove the container of the other in the middle of its tests. A relative path in `BindMounts` is another setting, too,
  because it leads to another directory in every checkout.
- **Disposing the object does not remove the container**, not even in the run that has created it. `RemoveAsync` does,
  or `docker rm --force --volumes orders-tests-sql`. Its ports stay open as long as it runs, so open them only for this
  machine.
- **It has the data of the earlier runs.** Give every run a database of its own, or clear the tables first. Ask the
  database itself whether the schema is there: a killed run may have left a part of it.
- **Its network and its volumes have to stay, too.** Get them with `GetOrCreateNetworkAsync` and
  `GetOrCreateVolumeAsync`, and do not dispose them.
- **A setting that changes with every run**, for example a random password, replaces the container every time. So does
  an image that every run builds: many engines give it a new id even if nothing has changed. And if the container has
  the label by which your tests [clean up](#cleaning-up-after-a-killed-run), the next run removes it.
- Files that you copy into the container and the contents of `BindMounts` are not compared. If they matter, give the
  container a label with their version.

A build machine that begins empty gains nothing from this.

## Removing

`RemoveAsync` removes the container, running or not, together with its anonymous volumes, and so does `DisposeAsync` of
the object that `CreateContainerAsync` returned. [Named volumes](#volumes) stay. Both methods return when the container
is gone and its name is free. `DisposeAsync` does not throw: a failure goes to
[`DockerEngineOptions.CleanupFailed`](errors.md#disposeasync-does-not-throw).

A process that still runs is killed and gets no time to finish. If it has something to save, for example to a named
volume, call [`StopAsync`](#stopping) before.

## Cleaning up after a killed run

A process that is killed disposes nothing. Give the containers a label, and at the start of the next run remove what has
it:

<!-- snippet: Containers.CleanUp -->
```csharp
// Once, at the start of the run: later this would also remove the containers of its other tests.
// The directory tells the runs of two checkouts on one machine apart.
var labels = new Dictionary<string, string> { ["orders-tests"] = AppContext.BaseDirectory };
await docker.RemoveContainersAsync(new ContainerFilter { Labels = labels });

await using var redis = await docker.CreateContainerAsync(new ContainerOptions
{
    Image = "redis:alpine",
    Labels = labels,
});
```

- The filter also finds the containers of this run, and those of another one that still goes on in the same directory.
  So clean up before the first container, and not in the fixture of a test class: xUnit runs test classes at the same
  time. [Getting started](getting-started.md#when-a-run-is-killed) has a class that does it once.
- If several CI containers or machines share one engine, their directories can be the same, and each run would remove
  the containers of the others. Add what tells them apart to the value, for example the number of the build agent.
- The value is compared letter by letter. On Windows a run from `c:\src\orders` does not find what one from
  `C:\Src\Orders` has left.
- Cancelling `CreateContainerAsync` can leave a container behind, too, because the engine may already be creating it. It
  has the label as well.
- When one of several `CreateContainerAsync` in a `Task.WhenAll` fails, you get none of the containers, although the
  others exist. Keep the tasks in an array: when `Task.WhenAll` throws, all of them have ended, and you can dispose the
  `Result` of those that succeeded.
- The network of a killed run stays, and so can the one of a cancelled `CreateNetworkAsync` or
  `GetOrCreateNetworkAsync`. The next `GetOrCreateNetworkAsync` uses it again, but then only `RemoveAsync` removes it.
- A volume stays in the same way, with the files of the killed run. To begin without them, remove the containers first,
  then the volume that `GetOrCreateVolumeAsync` returns, and call `CreateVolumeAsync`.

`RemoveContainersAsync` refuses an empty filter, because that would match every container of the engine.

Ctrl+C ends a console program without disposing anything, too. One line removes the container before the end:

<!-- snippet: Containers.CancelKeyPress -->
```csharp
Console.CancelKeyPress += (_, _) => redis.DisposeAsync().AsTask().Wait();
```

## Settings without an option

`ConfigureRequest` changes the JSON that creates the container, after all options are in it:

<!-- snippet: Containers.ConfigureRequest -->
```csharp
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
```

The names are those of `POST /containers/create` in the [Engine
API](https://docs.docker.com/reference/api/engine/version/v1.44/). For some options of `docker run` they are these, with
`host` for `request["HostConfig"]!`:

| `docker run` | JSON |
|---|---|
| `--hostname orders` | `request["Hostname"] = "orders"` |
| `--tty --interactive` | `request["Tty"] = true`, `request["OpenStdin"] = true` |
| `--stop-signal SIGINT` | `request["StopSignal"] = "SIGINT"` |
| `--add-host db:10.0.0.5` | `host["ExtraHosts"] = new JsonArray("db:10.0.0.5")` |
| `--dns 10.0.0.2` | `host["Dns"] = new JsonArray("10.0.0.2")` |
| `--cpus 1.5` | `host["NanoCpus"] = 1_500_000_000` |
| `--shm-size 1g` | `host["ShmSize"] = 1024 * 1024 * 1024` |
| `--privileged` | `host["Privileged"] = true` |
| `--cap-add NET_ADMIN` | `host["CapAdd"] = new JsonArray("NET_ADMIN")` |
| `--init` | `host["Init"] = true` |
| `--read-only` | `host["ReadonlyRootfs"] = true` |
| `--gpus all` | `host["DeviceRequests"] = new JsonArray(new JsonObject { ["Count"] = -1, ["Capabilities"] = new JsonArray(new JsonArray("gpu")) })` |

To find the name for another option, look at a container that has it with `docker inspect`: what is under `HostConfig`
there is under `HostConfig` here, and what is under `Config` is at the top.

- The engine says nothing about a name that it does not know or that is in the wrong place. So look at your container
  with `docker inspect`, too.
- `Mounts` already has the `BindMounts` and the `Volumes`: add to it, because a new array would drop them.
- `NetworkingConfig` is there only if `NetworkAliases` has something in it.
- The platform is not in this JSON. A missing image is pulled, and an image is built, for the one in the environment
  variable `DOCKER_DEFAULT_PLATFORM`, for example `linux/amd64` on an ARM machine, and the container has it, too. But if
  the engine also has the image for its own platform, the container can get that one.

### Restart policies

<!-- snippet: Containers.RestartPolicy -->
```csharp
var options = new ContainerOptions
{
    Image = "redis:alpine",
    ConfigureRequest = request =>
        request["HostConfig"]!["RestartPolicy"] = new JsonObject { ["Name"] = "on-failure" },
};
```

- With the policy `on-failure` Docker starts the container again when it ends with an exit code other than zero, but not
  after `StopAsync` or `KillAsync`. A [wait](readiness.md#what-they-have-in-common) still ends when the container stops.
- `request["HostConfig"]!["AutoRemove"] = true` removes the container as soon as it stops, like `docker run --rm`. Then
  it cannot start again, `WaitForExitAsync` fails when the container is gone already, and the message of a failed wait
  may lack the log. Docker refuses it together with a restart policy.
