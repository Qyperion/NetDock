# Release

A tag `v<version>` is a release. [release.yml](../../.github/workflows/release.yml) checks the version, runs
`verify.yml` and `oldest-engine.yml` for the tagged commit and waits for an approval. Then it publishes to nuget.org the
package that `verify.yml` has built and tested; nothing is built again.

## The version

The versions follow [Semantic Versioning](https://semver.org/). What changed in
[NetDock.txt](../../tests/NetDock.Tests/PublicApi/NetDock.txt) since the last release decides:

- A line is gone or different: a new major version. The same goes for a documented behavior that changes.
- Only new lines: a new minor version. But a new `required` property and a new `abstract` member break code, too, so
  they need a major one.
- No change: a new patch version.

So code that works with a version works with every later one of the same major version. A minor version can still:

- change the texts of exceptions and of `Log`, and the default time limits
- add values to enumerations and properties to records, which `==` and `ToString` then include
- use a newer version of the Engine API, now at most 1.44, which can change the JSON in `ConfigureRequest`
- drop versions of .NET and Docker Engine that their makers no longer support

## Releasing

1. Run the integration tests on Windows with Docker Desktop, with more containers in the stress test than usual. CI has
   no Docker Desktop and only imitates how it names an old port after a restart. In PowerShell:

```shell
dotnet build -c Release
$env:REQUIRE_DOCKER = '1'
$env:STRESS_SIZE = '16x20'
dotnet test --project tests/NetDock.IntegrationTests -c Release --no-build
```

2. Start [newest-engine.yml](../../.github/workflows/newest-engine.yml) by hand, unless its last weekly run was on the
   same commit. It is not a part of the release run.
3. Rename the section `## Unreleased` in [CHANGELOG.md](../../CHANGELOG.md) to `## <version>` and commit that as
   `chore(release): <version>`. Without this section the workflow stops.
4. Push the commit and its tag:

```shell
git push origin main
git tag v<version>
git push origin v<version>
```

5. Wait until `verify` and `oldest-engine` have passed in the run of the tag. The artifact `packages` has the files that
   will be published.
6. Approve the deployment to `nuget`.
7. Look at the page on nuget.org: README, license, repository and symbols. Build an application for .NET 10 and one for
   .NET 11 with the new version.
8. Create the release on GitHub with the section of the changelog.
9. Set `PackageValidationBaselineVersion` in [src/Directory.Build.props](../../src/Directory.Build.props) to the
   released version. From then on `dotnet pack` fails when a change would break code that uses this version, except for
   a new `required` property, which it does not notice. Only a new major version may break code: remove the property
   before its first such change, and set it again after its release.

## When something goes wrong

- **Before the approval** nothing is published. Reject the deployment, fix the problem in a new commit, delete the tag
  with `git push origin --delete v<version>` and `git tag --delete v<version>`, and tag the new commit.
- **When publishing fails**, use **Re-run failed jobs**. What nuget.org already has is skipped.
- **A published version stays as it is.** Release the next patch version, and unlist the broken one on nuget.org.

## Settings that this needs

All of them have to exist before the first tag. GitHub creates a missing environment by itself, without a reviewer, and
then nobody has to approve the package.

On GitHub:

1. an environment `nuget` with a required reviewer and with `v*` as the only tags that may deploy
2. a repository variable `NUGET_USER` with the name of the nuget.org profile, which is not the email address
3. private vulnerability reporting, on which [SECURITY.md](../../SECURITY.md) relies

On nuget.org, under **Trusted Publishing**, a policy with the owner and the name of the repository, the workflow file
`release.yml` and the environment `nuget`. For the first release it has to allow new packages. The workflow exchanges
its GitHub token for a key that is valid for one hour, so no key is stored anywhere.

## A package without a release

```shell
dotnet pack src/NetDock -c Release -o artifacts/packages
```

This package has the version `0.1.0-local` and does not name the commit that it was built from.
