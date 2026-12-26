# Contributing

Report a bug with the form for issues. Open an issue before a larger change, too: some things are left out on purpose,
such as Podman, Swarm and a package for each test framework. A small fix can come as a pull request at once.

- [Testing](docs/maintaining/testing.md) says how to build and test. The build needs exactly the .NET SDK of
  [global.json](global.json).
- A change of behavior comes with a test that fails without it.
- A change of the public API also changes [NetDock.txt](tests/NetDock.Tests/PublicApi/NetDock.txt).

Report a vulnerability in private, as [SECURITY.md](SECURITY.md) describes.
