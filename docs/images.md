# Images

Pulls and builds run the `docker` command, because it has your registry logins, BuildKit and `.dockerignore`. It has to
be in `PATH`, also for the pull of a missing image, and a build needs its buildx plugin. Docker Desktop has the plugin,
and on Linux it is the package `docker-buildx-plugin`. Except for [Compose files](compose.md), everything else works
without the command.

## Pulling

`CreateContainerAsync` pulls an image that the engine does not have. Containers that one connection creates at the same
time share one pull. `ContainerOptions.PullPolicy` changes when it pulls:

- `Missing` is the default. It never looks for a newer image, so `latest` stays what it was at the first pull.
- `Always` pulls at every call, also when `GetOrCreateContainerAsync` then finds the container.
- `Never` throws when the engine does not have the image. Use it for the tag of an image that you build yourself:
  otherwise Docker looks for a missing one in the public registry. The id of a built image needs no
  policy: by default it is never looked for there.

`PullImageAsync` pulls without creating a container, for example before the tests, so that the first one does not wait
for the download. A pull has no time limit; a cancellation token ends it.

## Building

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

- Create containers with the `Id` of the image and not with its tag. The tag leads to the last build that has it, which
  can be one of another run on the same machine. The id never leads to another image.
- An image stays until you remove it, with `await using var image` or with `RemoveAsync`. Remove its containers first.
  The next build is nearly as fast without it, because Docker keeps the layers in its build cache. If a build of other
  files has taken the tag in the meantime, the image of that build stays.
- A relative `Dockerfile` starts at `ContextPath`. For `docker build --file` it would start at the current directory.
- A relative `ContextPath` starts at the current directory, which in a test depends on the runner, so give a full path.
- `Target` names the stage to build, for example one that runs migrations. Without it the last one is built.
- When a build fails, the message of the exception ends with the last lines of its output.
- Give builds that can go on at the same time tags of their own, also those of two test projects of one solution. An
  engine with the containerd image store drops an image when another build takes its tag, and then the id no longer
  creates a container. Without that store the old image stays without a name. Two builds of the same files can be one
  image, for example without that store: if they also have the same tag, removing it for one of them removes it for
  both.

## Secrets

A build that needs a password or a token, for example for a private NuGet feed, gets it through `Secrets`. The
Dockerfile reads it as a file, only in the instruction that asks for it, and neither the image nor the build records of
Docker keep it:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG CONFIGURATION
COPY . .
RUN --mount=type=secret,id=feed-token \
    FEED_TOKEN="$(cat /run/secrets/feed-token)" dotnet publish src/Orders.Api -c $CONFIGURATION -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
COPY --from=build /app /app
ENTRYPOINT ["dotnet", "/app/Orders.Api.dll"]
```

A Dockerfile that expects the value in an `ARG` gets it through `SecretArguments`. To Docker these are ordinary build
arguments, and it keeps them in two places:

- **In the image.** `docker history` shows the value of every build argument that is declared in the stage that you
  build, which is the last one or `Target`, or in a stage from which that one starts with `FROM`. So declare a secret
  only in a stage from which the others copy files with `COPY --from`.
- **On the machine that built it.** `docker buildx history inspect` shows the build arguments of every build, also of a
  failed one, whichever stage declares them. So does Docker Desktop.

The values of both do not appear in exceptions, in `Log` or in the command line, which other users of the machine may
see. But an exception has the last lines of the build output, and only a value that is printed there as it was given is
hidden. A tool that prints a part of it, or an encoded form such as Base64, reveals it.

The `docker` command gets each of the `SecretArguments` as an environment variable with the name of the argument. Do not
use a name that the command itself reads, such as `HTTPS_PROXY`. `BuildImageAsync` refuses the names that the library
itself sets or removes for the command: `DOCKER_HOST`, `DOCKER_CONTEXT`, `DOCKER_TLS`, `DOCKER_TLS_VERIFY`,
`DOCKER_CERT_PATH`, `DOCKER_BUILDKIT` and `BUILDX_BUILDER`. A value that is no secret can have such a name in
`Arguments`, and one that is a secret in `Secrets`.
