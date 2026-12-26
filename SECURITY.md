# Security policy

## Supported versions

Security fixes go to the latest released version of `NetDock`.

## Reporting a vulnerability

Report it privately with **Report a vulnerability** on the security tab of the repository. Do not open an issue or a
pull request for it.

Name the version of the package, the version of Docker Engine and the operating system, and describe how to reproduce
the problem and what an attacker gains. The fix comes as a new version, and the advisory is published together with it.

Vulnerabilities of Docker itself belong to [Docker](https://github.com/moby/moby/security/policy).

## What to expect from the library

- Whoever can use a Docker engine controls the machine that it runs on. The library has the same access as the `docker`
  command, and so has every program that uses it. A `tcp` address without TLS gives that access to everybody who can
  reach the port.
- Published ports are open on all network interfaces of the host. [Containers](docs/containers.md#ports) shows how to
  keep them on the machine.
- Builds, pulls and Compose projects start the `docker` command from `PATH`, and never a program of that name in the
  current directory, where a repository or a container may have put it.
- The values of `Secrets` and `SecretArguments` of a build and, during the start, of `ComposeOptions.SecretEnvironment`
  are kept out of command lines, exceptions and logs. But an exception has the last lines of the output, where a tool
  may have printed a part of a value or an encoded form. Docker keeps the values of `SecretArguments` in
  [two other places](docs/images.md#secrets).
- The exception of a failed wait has the end of the log of the container, with everything that the container has written
  there.
