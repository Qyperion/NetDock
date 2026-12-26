# Compose files

`StartComposeProjectAsync` starts the services of Compose files with `docker compose up`. `GetContainerAsync` gives the
container of a service with all the methods that [other containers](containers.md) have. Disposing the project
[removes](#what-is-removed) what Compose created for it.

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

This needs the `docker` command in `PATH` and its `compose` plugin, version 2.19 or newer. Docker Desktop has the
plugin, and on Linux it is the package `docker-compose-plugin`. A service with `build` also needs the [buildx
plugin](images.md).

- A relative path in `Files` starts at the current directory, which in a test depends on the runner, so give full paths.
  Paths in the files themselves start at the directory of the first one. A later file adds to the earlier ones and
  overrides them. Only these files count: name a `compose.override.yaml` as well, which `docker compose up` would add by
  itself. Without it a service may have no ports, for example.
- `Services` names the services to start, if you do not need all of them. Those that they depend on start, too.
- When the method returns, the containers run, but they may not be ready yet: [wait](readiness.md) for them. Compose
  itself waits only where a `condition` under `depends_on` says so.
- Pulling, building and such conditions take as long as they need. A cancellation token ends the start.
- If a service has several containers, `GetContainerAsync` gives the first one. `ListContainersAsync` finds all of them
  by the labels `com.docker.compose.project` and `com.docker.compose.service`.

## The name of the project

Compose names a project after the directory of its files. With this name a test would take over the containers that a
developer has started there, and at the end it would remove them with their data. So every call gets a new name, for
example `netdock-1a2b3c4d5e6f`, and the same files can run several times at the same time.

Some settings in the files prevent that:

- **A fixed host port**, such as `"5432:5432"`, a `container_name` and a network with a fixed `subnet` can be used only
  once. The start fails while another container or network has them. Docker Desktop [does not
  notice](containers.md#ports) when a Windows program uses the port, for example a PostgreSQL that is installed there.
  The project then starts, and the test can reach that program instead.
- **A volume or a network with a `name`** is the same one for every project. The test then works with the data of the
  developer. Compose only warns about it, and the warning goes to `DockerEngineOptions.Log`. What belongs to another
  project stays when yours is removed.
- **A mounted directory with data**, such as `./data:/var/lib/postgresql/data`, is also the same for every project, and
  Compose does not warn about it. The test then reads and changes the files of the developer, perhaps while another
  server uses them.

A second file for the tests can reset them:

```yaml
services:
  db:
    container_name: !reset null
    ports: !override ["5432"]
volumes:
  data:
    name: !reset null
```

Docker then chooses the host port, and `GetHostEndpointAsync` tells which. `volumes: ["/var/lib/postgresql/data"]` gives
a service an empty volume in place of the directory that is mounted there, and its other mounts stay.
`ipam: !reset null` gives a network a free subnet. If a service has a fixed `ipv4_address` in this network, reset that
as well: `ipv4_address: !reset null`. The two tags need Compose 2.24.4 or newer.

## Cleaning up after a killed run

A process that is killed disposes nothing. With a `ProjectName` of your own, the next run can remove what is left:

<!-- snippet: Compose.ReplaceExisting -->
```csharp
await using var orders = await docker.StartComposeProjectAsync(new ComposeOptions
{
    Files = [composeFile],
    ProjectName = "orders-tests",
    ReplaceExisting = true,
});
```

- This also removes the project of a run that still goes on, so only one run at a time can have the name. That other run
  leaves the new project alone: its `GetContainerAsync` throws from then on, and at its end it removes nothing. Because
  it may still be starting, the removal begins when nothing of its project has been created for two seconds.
- Without `ReplaceExisting` a name is refused as long as Docker has anything of a project with this name, even if that
  is only a volume. A small volume `orders-tests_netdock` belongs to the project and holds the name, so of several
  starts at the same time only one succeeds.
- A project that somebody starts with the `docker` command is not noticed while it still pulls or builds images. So
  choose a name that nobody else uses.
- If a run is killed or replaced while its `docker compose up` still pulls or builds images, this command goes on and
  creates the containers later. The new start can then fail because the name of a container is already in use. Start
  again, or first end that `docker` process.

If the library chose the name, `docker compose ls --all` shows the project, and this removes it:

```shell
docker compose --project-name netdock-1a2b3c4d5e6f down --volumes --rmi local
```

## Variables

`Environment` has the values of variables such as `${TAG}` in the files. They come before the environment variables of
your process, and those come before a file `.env` in the directory of the first file. Profiles are a variable, too:
`Environment = { ["COMPOSE_PROFILES"] = "debug" }`.

Secrets belong in `SecretEnvironment`. Compose gets them in the same way, but `***` stands in their place in the
exceptions of the start and in `Log`. Later the log of a container, also in the message of a failed
[wait](readiness.md), shows what the container has written.

When a variable has no value, Compose goes on without one and warns, and the warning goes to `Log`. With `${TAG:?}` the
start fails instead.

Names that would have no effect are refused: those that the library sets or removes for the command, as in
[`SecretArguments`](images.md#secrets), and `COMPOSE_FILE` and `COMPOSE_PROJECT_NAME`, for which there are `Files` and
`ProjectName`.

## What is removed

Disposing the project removes its containers with their anonymous volumes, its networks, its named volumes with all
data, and the images that Compose built and named for it. So Compose builds these images anew for every project, with
the build cache of Docker. Compose 2.37 and 2.38 do not mark what they build with Bake, so the library sets
`COMPOSE_BAKE=false`, unless you have set this variable.

- What the files declare as `external` stays. What a service with `provider` has created outside of Docker stays, too.
  To remove it, run `docker compose --file compose.yaml --project-name <name> down` with the `Name` of the project
  before you dispose it.
- An image to which the files give a name, with `image` beside `build`, stays as well, and the next start takes it as it
  is. `Build = true` builds it again. On an engine without the containerd image store, every such build leaves the image
  of the one before without a name.
- The containers are killed and get no time to finish. Call `StopAsync` first to give it to them.
- A network stays while a container of your own runs in it, so dispose that one first. A failure goes to
  [`DockerEngineOptions.CleanupFailed`](errors.md#disposeasync-does-not-throw).

## When a start fails

The exception has the warnings of Compose and the last lines of what the command has written. Compose often says only
that a container has failed. So the exception also has the end of the log of every container that ended with an exit
code other than zero, is unhealthy or was started again by its restart policy:

```text
Docker failed to start Compose project 'netdock-1a2b3c4d5e6f' of '/src/orders/compose.yaml': exit code 1.
...
service "migration" didn't complete successfully: exit 3
Container 'netdock-1a2b3c4d5e6f-migration-1':
State: Exited, exit code 3
End of its log:
no user orders
```

Before the exception reaches you, the library removes what the start has created, and it does the same when you cancel
the start. That takes a few seconds: the engine still creates the containers for which Compose has asked, and the
library waits until no more come. Only a container for which Docker first copies many files from the image into a new
volume can take longer, and then it stays.
