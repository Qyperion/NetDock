# Testing

The build needs the .NET SDK of [global.json](../../global.json), and the tests run on the .NET 10 runtime. All commands
start in the root of the repository.

```shell
dotnet build -c Release
dotnet test --project tests/NetDock.Tests -c Release --no-build
dotnet test --project tests/Documentation -c Release --no-build
dotnet test --project tests/NetDock.IntegrationTests -c Release --no-build
dotnet format --verify-no-changes
```

| Project | Tests | Docker |
|---|---|---|
| `NetDock.Tests` | the requests to the engine, the reading of its answers, the calls of the `docker` command | no |
| `Documentation` | the examples and links of the Markdown files | no |
| `NetDock.IntegrationTests` | the library with a real engine; the `docker` command checks the result | Linux containers |

`NetDock.FakeDocker` is the program that the unit tests start in place of `docker`. `NetDock.PackageTest` is not in the
solution: see [The package](#the-package).

On macOS the unit tests need two more loopback addresses, which stay until the next start of the machine:

```shell
sudo ifconfig lo0 alias 127.0.0.2
sudo ifconfig lo0 alias 127.0.0.3
```

On Windows one unit test makes .NET add a certificate to the store of intermediate authorities, and removes it again. If
somebody kills the run just then, `CN=intermediate authority of a NetDock test` stays there. Nothing trusts it.

## Integration tests

They need an engine with Linux containers, the `docker` command with its plugins `buildx` and `compose`, and the images
`alpine` and `redis:alpine`, which Docker pulls if they are missing. One test pulls `hello-world:linux` every time. The
three images stay in the engine. Without Docker the integration tests are skipped. With the environment variable
`REQUIRE_DOCKER=1` they fail instead, so that CI does not pass without them.

On macOS `TMPDIR` has to name a directory that the virtual machine of the engine shares and may write to, because the
bind mounts of the tests are there. Two cases with IPv6 are skipped: Lima opens published ports only for IPv4.

Everything that they create has the label `integration-test-run` with the id of the run, and a run removes only what has
its own id. The networks and volumes that the library creates have the id in their name instead, `test-<id>-…`. If
somebody kills a run, its containers stay. Look for them with

```shell
docker ps --all --filter label=integration-test-run
```

and remove them by their id. Another run may be going on, so do not remove everything that has the label, and never use
a `prune` command.

`StressTests` puts the engine under load: in every round, many containers at the same time are created, started, killed,
started again and removed. `STRESS_SIZE=16x20` means 16 containers in each of 20 rounds. The default is `8x3`.

When several containers of a network stop at the same time, Docker Engine before 29.10.1 can take the network for one in
use although it is empty: `has active endpoints`. Up to 28.0 it loses count of them, and later it
[remembers one that is gone](https://github.com/moby/moby/pull/54281). Only a restart of the engine helps. The tests
accept such a network on these engines, but only if no container belongs to it.

## The package

`NetDock.PackageTest` installs the package like any other program, is compiled to native code with warnings as errors,
and uses the library once with a real engine:

```shell
dotnet pack src/NetDock -c Release -o artifacts/packages
dotnet publish tests/NetDock.PackageTest -c Release -o artifacts/package-test
artifacts/package-test/NetDock.PackageTest
```

The compiler needs the C++ tools of Visual Studio on Windows and `clang` on Linux. Without them, publish with
`-p:PublishAot=false -p:PublishTrimmed=true`: that still finds what trimming removes.

## The public API

A unit test compares the public API with
[NetDock.txt](../../tests/NetDock.Tests/PublicApi/NetDock.txt). To accept a change that you want,
run the unit tests with the environment variable `ACCEPT_PUBLIC_API=1` and commit the file. A line that is gone or
different breaks code that uses the library, see [release](release.md#the-version).

## Coverage

The unit tests alone run about 99 % of the lines. This writes a report that names the others:

```shell
dotnet test --project tests/NetDock.Tests -c Release --no-build --coverage --coverage-settings tests/coverage.settings.xml --coverage-output-format cobertura
```

[coverage.settings.xml](../../tests/coverage.settings.xml) leaves out what the compiler generates.
[coverage.yml](../../.github/workflows/coverage.yml) does the same for every push to `main` and sends the report to
Codacy, from where the badges of the README get their numbers. For that the repository needs the secret
`CODACY_PROJECT_TOKEN`, a repository API token of Codacy. Such a token is valid for a year at most. After that the
upload fails, although the run stays green, and the badge keeps its last number.

## Examples in the documentation

The C# in the Markdown files is a copy of code in `tests/Documentation/Examples`, which the build compiles. There an
example stands between `// snippet: Name` and `// endsnippet`; parts with the same name belong together. In the Markdown
file `<!-- snippet: Name -->` stands in the line before the code.

Change the example first and copy it into every document that shows it. A test fails when a copy differs, when a block
has no such line before it and when no document shows an example. Only blocks of `shell`, `text`, `yaml` and
`dockerfile` need no example, and blocks of `cs`, which have C# for another library.

## CI

[verify.yml](../../.github/workflows/verify.yml) runs all of this except the coverage for every push to `main` and every
pull request: on Windows, on Ubuntu with an x64 and with an ARM64 processor, and on macOS. Docker on the Windows
machines of GitHub runs only Windows containers, and on those with macOS there is none, so the integration tests and the
program of the package run on Ubuntu. On Windows only one integration test runs, which connects over the named pipe and
needs no container.

[newest-engine.yml](../../.github/workflows/newest-engine.yml) runs the integration tests on macOS with the newest
versions of Docker Engine, Compose and buildx, every week and by hand. The engine runs in a virtual machine of Lima.
GitHub allows one only on its machines with an Intel processor.

[oldest-engine.yml](../../.github/workflows/oldest-engine.yml) runs the integration tests with Docker Engine 23, without
the few that expect what only newer engines do: every week, by hand and before every release.

GitHub switches the weekly runs off when nothing has happened in the repository for 60 days.

## Updating the SDK and the test packages

Dependabot proposes new versions of the actions only. The version of the SDK is in [global.json](../../global.json), and
that of the .NET 10 SDK, which brings the runtime of the tests, is the `dotnet-version` in all four workflows above.
The test packages are in [Directory.Packages.props](../../Directory.Packages.props). After each such change write the
lock files anew and commit them:

```shell
dotnet restore --force-evaluate
```

Otherwise the restore of CI fails with NU1004, also after a change of the SDK alone: every SDK brings its own version of
`Microsoft.NET.ILLink.Tasks`.
