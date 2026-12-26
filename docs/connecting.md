# Connecting

`DockerEngine.ConnectAsync()` connects to the engine that the `docker` command uses, so `docker ps` shows the containers
of your code. The first of these that is set decides:

1. `DockerEngineOptions.Endpoint`
2. the address in the environment variable `DOCKER_HOST`
3. the context in the environment variable `DOCKER_CONTEXT`
4. the context that `docker context use` selected; `docker context ls` marks it with an asterisk
5. the default address: `npipe:////./pipe/docker_engine` on Windows, `unix:///var/run/docker.sock` elsewhere

As with the `docker` command, the address in `DOCKER_HOST` may leave out `tcp://`, the host if it is this machine, and
the port `2375`, so `:2376` is another port of this machine. The contexts are in the directory `.docker` of your home
directory, on Windows the one in the variable `USERPROFILE`, or in the directory that `DOCKER_CONFIG` names.

If an engine listens only on `127.0.0.1`, write that on Windows and not `localhost`. `localhost` stands for `::1` first,
and every request would need about two seconds to find out that nobody listens there.

When no engine answers at all, the exception names the address and the setting that it comes from:

```text
Docker failed to tell its version: The pipe does not exist. The address npipe:////./pipe/dockerDesktopLinuxEngine comes from
the current Docker context 'desktop-linux'. Is Docker running, and may this user connect to it?
```

When an engine is there but does not answer in time, the message says
`no answer within 120 s (DockerEngineOptions.RequestTimeout)` and names the address in the same way.

One connection is enough for the whole process, and several threads may use it at the same time. Create it first and
dispose it last, as a series of `await using` does by itself.

Disposing the connection removes no containers, networks, volumes, images or [Compose projects](compose.md). Everything
that still uses it fails with a `DockerException`: builds, pulls, waits, copies, followed logs, commands in a container
and starts of Compose projects. `DisposeAsync` stops the `docker` commands that run for it and waits until they have
ended, but a command in a container keeps running. What the start of a Compose project has created by then stays, too.

## Options

<!-- snippet: Connecting.Options -->
```csharp
await using var docker = await DockerEngine.ConnectAsync(new DockerEngineOptions
{
    Endpoint = new Uri("tcp://build-server:2375"),
    ReadinessTimeout = TimeSpan.FromMinutes(3),
    Log = Console.WriteLine,
});
```

- `CertificateDirectory` turns on [TLS](#tls) for `Endpoint`.
- `RequestTimeout`, two minutes by default, is for single requests. The time that you give to `StopAsync` is added to
  it. Builds, pulls, starts of Compose projects, copies, commands in a container and logs have no limit. A cancellation
  token ends them. Of a command it ends only the waiting: the command keeps running. If the machine of a `tcp` address
  disappears, commands and followed logs fail after about two minutes.
- `ReadinessTimeout`, one minute by default, is for the [`Wait…` methods](readiness.md).
- `HttpAttemptTimeout`, five seconds by default, is for one attempt of `WaitForHttpAsync`.
- `Log` gets a line for every request and every `docker` command, the first thing to look at when something goes wrong.
  The bodies of requests, and with them the environment variables of your containers, are not in it. Several threads
  call it.
- `CleanupFailed` gets what [`DisposeAsync` does not throw](errors.md#disposeasync-does-not-throw).

All timeouts take `Timeout.InfiniteTimeSpan` for no limit. For an option that can never work, such as a timeout of zero
or a relative `Endpoint`, `ConnectAsync` throws an `ArgumentException`.

## TLS

An engine that other machines can reach should speak TLS and accept only clients with a certificate, as `docker:dind`
does by default:

<!-- snippet: Connecting.Tls -->
```csharp
await using var docker = await DockerEngine.ConnectAsync(new DockerEngineOptions
{
    Endpoint = new Uri("tcp://build-server:2376"),
    CertificateDirectory = "/home/ci/certificates",
});
```

The directory has the files that the `docker` command expects in `DOCKER_CERT_PATH`:

- `ca.pem` has the root certificate. The certificate of the engine has to come from this authority, and to name the host
  of `Endpoint`, here `build-server`, in its subject alternative names.
- `cert.pem` and `key.pem` are your own certificate and its key, without a password. If one of them is missing, the
  engine gets no certificate, which only an engine without `--tlsverify` accepts.

Keys can be RSA or those of the curves P-256 and P-384: .NET cannot read Ed25519, and Windows does not use P-521 for
TLS. The files have to begin without a byte order mark, because the `docker` command, which gets them as well, does not
accept one. On Windows .NET keeps your key in a file of the user until the connection is disposed, and a process that is
killed leaves it there.

Without `Endpoint` the settings of Docker decide, as they do for the `docker` command. So a CI job that sets the
following variables for the command needs no options:

- `DOCKER_TLS_VERIFY` turns on TLS for the address in `DOCKER_HOST`, with any value, even `0`. The certificates are in
  `DOCKER_CERT_PATH`, or else in the directory with the Docker configuration. If neither an address nor a context is
  set, the engine is at port 2376 of this machine.
- `DOCKER_TLS` does the same without checking the certificate of the engine. Nobody then notices when another server
  answers in place of the engine. That is why the library has no option for it.
- A Docker context has certificates of its own. If it has no `ca.pem`, the root authorities of the system count.

When one side does not accept the other, the exception says why:

```text
Docker failed to tell its version: the engine wants a client certificate, and /home/ci/certificates does not have both
cert.pem and key.pem. The address tcp://build-server:2376 comes from DockerEngineOptions.Endpoint.
```

If an authority between the root and you has issued your certificate, append its certificate to `cert.pem`. Windows
sends such a certificate only from its own store. .NET therefore adds it there to the intermediate authorities, of the
machine if the process runs as administrator and otherwise of the user, where it stays.

## The docker command

Builds, pulls and [Compose projects](compose.md) start the `docker` command that comes first in `PATH`. A program of
that name in the current directory does not count, although Windows would prefer it: it may have come with a repository
that you checked out, and it would get your [secret build arguments](images.md#secrets).

They go to the engine of the connection with the same certificates, even if `Endpoint` names another one than the
settings of Docker, or if the current context or `DOCKER_HOST` has changed since you connected.

## Where published ports are

`DockerContainer.GetHostEndpointAsync` tells to which host and port to connect. For a port that is open on all
addresses the host is `DockerEngine.Host`. That is `localhost` for a pipe or a socket, and for a `tcp` address its host.
An engine at `0.0.0.0` or `[::]` is on this machine, so there it is `127.0.0.1` or `[::1]`. If the
[`HostAddress`](containers.md#ports) of the port is a single address, the host is that one.

A port can also be open on all addresses of IPv4 but not of IPv6, for example with `IPAddress.Any` as its `HostAddress`
or with an engine that has no IPv6. If the engine is on this machine, the host is then `127.0.0.1`, because `localhost`
can lead to IPv6 first. The other way round it is `[::1]`.

When Docker chooses the port, an engine before version 27 may open one for IPv4 and another one for IPv6. The result is
then `127.0.0.1` with the port of IPv4. `localhost` with this port could lead to another container.

If your code itself runs in a container that has the socket of its host, as in some CI systems, `localhost` is that
container, and the published ports are not there. Start this container with `--network host` on Linux, or with
`--add-host localhost:host-gateway` on Docker Desktop. Then your code reaches the ports that have no `HostAddress`. Or
put both containers into one network and use the name of the other container with its own port. `WaitForHttpAsync` asks
the published port, so then wait for a line of the log or with `WaitForPortAsync` instead.

## What is not supported

- SSH, whether the address or the Docker context asks for it, and Docker Engine before version 23. `ConnectAsync` throws
  and says why.
- Podman and Windows containers.
- An HTTP proxy on the way to the engine. For a `tcp` address the `docker` command uses `HTTP_PROXY` and `HTTPS_PROXY`,
  but the library always connects directly.

On macOS the library is tested with an engine in a virtual machine of Lima, which Colima and Rancher Desktop also use.
It finds the engines of these two, of Docker Desktop and of OrbStack through the current context, but has not been tried
with them. Lima opens a published port on macOS only for IPv4, so one with an IPv6 address as its `HostAddress` cannot
be reached there. It does that a moment after the start of the container, sometimes later than the process in it
listens. So wait with `WaitForHttpAsync` or with a connection of your own.

A `tcp` address without TLS has no protection: everybody who can reach the port controls the machine of the engine. Use
it only in a network that you trust. The same goes for an engine with TLS that accepts clients without a certificate.
