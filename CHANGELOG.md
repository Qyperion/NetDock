# Changelog

Changes to the `NetDock` package.

## 1.0.0

The first version:

- Containers, networks and volumes, copying files, commands and logs, and waiting until a container is ready, over the
  Docker Engine API, also with TLS.
- Pulling and building images and starting the services of Compose files with the `docker` command.
- A base class for test fixtures that works with xUnit v3, NUnit and MSTest, and containers that stay from one test run
  to the next.
- For .NET 10 and newer, and for Docker Engine 23 and newer with Linux containers on Windows, Linux and macOS. SSH,
  Podman and Windows containers are not supported.
