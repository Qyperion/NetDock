using NetDock.Images;
using NetDock.Tests.Fakes;

using System.Collections.Concurrent;

namespace NetDock.Tests.Images;

public sealed class BuildImageTests : IDisposable
{
    private readonly FakeDocker _docker = new();
    private readonly ConcurrentQueue<string> _log = [];
    private FileStream? _held;

    private ImageBuildOptions Options => new() { Tag = "orders-api", ContextPath = _docker.DirectoryPath };

    public void Dispose()
    {
        if (_held is not null)
        {
            _held.Dispose();
            DeleteDirectory(_held.Name);
        }

        _docker.Dispose();
    }

    [Fact]
    public async Task BuildImageAsync_AllOptions_AreOnTheCommandLineWithoutSecretValues()
    {
        // Arrange
        var options = new ImageBuildOptions
        {
            Tag = "orders-api:test",
            ContextPath = _docker.DirectoryPath,
            Dockerfile = "docker files/Api.Dockerfile",
            Target = "publish",
            Arguments = { ["FEED_URL"] = "https://feed/a b", ["EMPTY"] = "" },
            SecretArguments = { ["FEED_TOKEN"] = "t0ken", ["NO_TOKEN"] = "" },
            Secrets = { ["HTTPS_PROXY"] = "s3cret", ["feed.key"] = "k3y" },
        };

        // Act
        await _docker.CreateEngine().BuildImageAsync(options);

        // Assert
        var call = Assert.Single(_docker.Calls);
        string[] expected =
        [
            "build", "--iidfile", call.ArgumentAfter("--iidfile"), "--load", "--progress", "plain",
            "--tag", "orders-api:test", "--file", Path.Combine(_docker.DirectoryPath, "docker files", "Api.Dockerfile"),
            "--target", "publish",
            "--build-arg", "FEED_URL=https://feed/a b", "--build-arg", "EMPTY=", "--build-arg", "FEED_TOKEN", "--build-arg", "NO_TOKEN",
            "--secret", "id=HTTPS_PROXY,env=NETDOCK_SECRET_0", "--secret", "id=feed.key,env=NETDOCK_SECRET_1",
            _docker.DirectoryPath,
        ];
        Assert.Equal(expected, call.Arguments);
        Assert.Equal(
            new Dictionary<string, string?>
            {
                ["FEED_TOKEN"] = "t0ken",
                ["NO_TOKEN"] = "",
                ["NETDOCK_SECRET_0"] = "s3cret",
                ["NETDOCK_SECRET_1"] = "k3y",
            },
            call.ChangedVariables);
    }

    [Fact]
    public async Task BuildImageAsync_NoDockerfile_TakesTheOneInTheContext()
    {
        // Arrange
        var context = _docker.DirectoryPath + Path.DirectorySeparatorChar;

        // Act
        await _docker.CreateEngine().BuildImageAsync(new ImageBuildOptions { Tag = "orders-api", ContextPath = context });

        // Assert
        var call = Assert.Single(_docker.Calls);
        Assert.Equal(Path.Combine(context, "Dockerfile"), call.ArgumentAfter("--file"));
        Assert.Equal(context, call.Arguments[^1]);
    }

    [Fact]
    public async Task BuildImageAsync_AbsoluteDockerfile_StaysAsItIs()
    {
        // Arrange
        var dockerfile = Path.Combine(Path.GetTempPath(), "Elsewhere.Dockerfile");

        // Act
        await _docker.CreateEngine().BuildImageAsync(Options with { Dockerfile = dockerfile });

        // Assert
        Assert.Equal(dockerfile, Assert.Single(_docker.Calls).ArgumentAfter("--file"));
    }

    [Fact]
    public async Task BuildImageAsync_NameInBothDictionaries_ThrowsAndBuildsNothing()
    {
        // Arrange
        var options = new ImageBuildOptions
        {
            Tag = "orders-api",
            ContextPath = _docker.DirectoryPath,
            Arguments = { ["URL"] = "https://feed", ["TOKEN"] = "public" },
            SecretArguments = { ["TOKEN"] = "t0ken" },
        };

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => _docker.CreateEngine().BuildImageAsync(options));

        // Assert
        Assert.StartsWith(
            "ImageBuildOptions.SecretArguments has the key 'TOKEN', which Arguments has too.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_docker.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task BuildImageAsync_EmptyText_ThrowsAndBuildsNothing(string empty)
    {
        // Arrange
        var engine = _docker.CreateEngine();

        // Act
        var tag = await Assert.ThrowsAsync<ArgumentException>("options", () => engine.BuildImageAsync(Options with { Tag = empty }));
        var context = await Assert.ThrowsAsync<ArgumentException>("options", () => engine.BuildImageAsync(Options with { ContextPath = empty }));
        var dockerfile = await Assert.ThrowsAsync<ArgumentException>("options", () => engine.BuildImageAsync(Options with { Dockerfile = empty }));
        var target = await Assert.ThrowsAsync<ArgumentException>("options", () => engine.BuildImageAsync(Options with { Target = empty }));

        // Assert
        Assert.StartsWith("ImageBuildOptions.Tag is empty.", tag.Message, StringComparison.Ordinal);
        Assert.StartsWith("ImageBuildOptions.ContextPath is empty.", context.Message, StringComparison.Ordinal);
        Assert.StartsWith("ImageBuildOptions.Dockerfile is empty.", dockerfile.Message, StringComparison.Ordinal);
        Assert.StartsWith("ImageBuildOptions.Target is empty.", target.Message, StringComparison.Ordinal);
        Assert.Empty(_docker.Calls);
    }

    // They reach the command as environment variables, and the library sets or removes these itself.
    [Theory]
    [InlineData("DOCKER_HOST")]
    [InlineData("DOCKER_CONTEXT")]
    [InlineData("DOCKER_TLS")]
    [InlineData("DOCKER_TLS_VERIFY")]
    [InlineData("DOCKER_CERT_PATH")]
    [InlineData("DOCKER_BUILDKIT")]
    [InlineData("BUILDX_BUILDER")]
    public async Task BuildImageAsync_SecretWithTheNameOfAVariableOfTheLibrary_ThrowsAndBuildsNothing(string name)
    {
        // Arrange
        var options = Options with { SecretArguments = new Dictionary<string, string> { ["TOKEN"] = "t0ken", [name] = "s3cret" } };

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => _docker.CreateEngine().BuildImageAsync(options));

        // Assert
        Assert.StartsWith(
            $"ImageBuildOptions.SecretArguments has the key '{name}'. The docker command gets it as an environment variable, "
            + "and the library sets or removes this one itself. A value that is no secret can go into Arguments.",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Empty(_docker.Calls);
    }

    // On other systems it is another variable.
    [Fact]
    public async Task BuildImageAsync_SecretWithSuchANameInLowerCase_IsRefusedOnlyOnWindows()
    {
        // Act
        var exception = await Record.ExceptionAsync(() => _docker.CreateEngine().BuildImageAsync(
            Options with { SecretArguments = new Dictionary<string, string> { ["docker_host"] = "s3cret" } }));

        // Assert
        Assert.Equal(OperatingSystem.IsWindows(), exception is ArgumentException);
        Assert.Equal(OperatingSystem.IsWindows() ? [] : ["s3cret"], _docker.Calls.Select(c => c.Environment["docker_host"]));
    }

    // On the command line they concern only the build.
    [Fact]
    public async Task BuildImageAsync_ArgumentWithTheNameOfAVariableOfTheLibrary_IsOnTheCommandLine()
    {
        // Act
        await _docker.CreateEngine().BuildImageAsync(Options with { Arguments = new Dictionary<string, string> { ["DOCKER_HOST"] = "tcp://build" } });

        // Assert
        Assert.Equal("DOCKER_HOST=tcp://build", Assert.Single(_docker.Calls).ArgumentAfter("--build-arg"));
    }

    [Fact(
        Skip = "Only Windows takes names that differ in case for one environment variable.",
        SkipType = typeof(Platform),
        SkipUnless = nameof(Platform.IsWindows))]
    public async Task BuildImageAsync_SecretNamesThatDifferOnlyInCaseOnWindows_ThrowsAndBuildsNothing()
    {
        // Arrange
        var options = Options with { SecretArguments = new Dictionary<string, string> { ["USER"] = "", ["Token"] = "t0ken", ["TOKEN"] = "s3cret" } };

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => _docker.CreateEngine().BuildImageAsync(options));

        // Assert
        Assert.StartsWith(
            "ImageBuildOptions.SecretArguments has the keys 'Token' and 'TOKEN', which are one environment variable on Windows.",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Empty(_docker.Calls);
    }

    [Fact(Skip = "Windows takes them for one environment variable.", SkipType = typeof(Platform), SkipWhen = nameof(Platform.IsWindows))]
    public async Task BuildImageAsync_SecretNamesThatDifferOnlyInCaseElsewhere_KeepTheirValues()
    {
        // Act
        await _docker.CreateEngine().BuildImageAsync(
            Options with { SecretArguments = new Dictionary<string, string> { ["Token"] = "t0ken", ["TOKEN"] = "s3cret" } });

        // Assert
        var call = Assert.Single(_docker.Calls);
        Assert.Equal("t0ken", call.Environment["Token"]);
        Assert.Equal("s3cret", call.Environment["TOKEN"]);
    }

    // The rest of a key with '=' in it can be a secret, which must appear neither on the command line nor in the message.
    [Theory]
    [InlineData("", "", "has an empty key.")]
    [InlineData("TOKEN=t0ken", "", "has a key with '=' in it, which begins with 'TOKEN'.")]
    [InlineData("TOKEN", null, "has no value for 'TOKEN'.")]
    public async Task BuildImageAsync_ArgumentThatCannotWork_ThrowsAndBuildsNothing(string key, string? value, string problem)
    {
        // Arrange
        var engine = _docker.CreateEngine();
        var options = new ImageBuildOptions { Tag = "orders-api", ContextPath = _docker.DirectoryPath };
        var arguments = new Dictionary<string, string> { [key] = value! };

        // Act
        var plain = await Assert.ThrowsAsync<ArgumentException>("options", () => engine.BuildImageAsync(options with { Arguments = arguments }));
        var secret = await Assert.ThrowsAsync<ArgumentException>(
            "options", () => engine.BuildImageAsync(options with { SecretArguments = arguments }));
        var mounted = await Assert.ThrowsAsync<ArgumentException>("options", () => engine.BuildImageAsync(options with { Secrets = arguments }));

        // Assert
        Assert.StartsWith($"ImageBuildOptions.Arguments {problem}", plain.Message, StringComparison.Ordinal);
        Assert.StartsWith($"ImageBuildOptions.SecretArguments {problem}", secret.Message, StringComparison.Ordinal);
        Assert.StartsWith($"ImageBuildOptions.Secrets {problem}", mounted.Message, StringComparison.Ordinal);
        Assert.Empty(_docker.Calls);
    }

    [Fact]
    public async Task BuildImageAsync_FinishedBuild_ReturnsTheIdOfTheImageAndLeavesNoFile()
    {
        // Act
        var image = await _docker.CreateEngine().BuildImageAsync(new ImageBuildOptions { Tag = "orders-api", ContextPath = _docker.DirectoryPath });

        // Assert
        Assert.Equal("id of orders-api", image.Id);
        AssertNoFileIsLeft();
    }

    [Fact]
    public async Task BuildImageAsync_FailedBuild_ThrowsWithTheOutputWithoutSecretValues()
    {
        // Arrange
        _docker.With("error.txt", "#5 0.2 login with t0ken and s3cret\nERROR: failed to solve\n").With("exit-code.txt", "1");
        var options = new ImageBuildOptions
        {
            Tag = "orders-api",
            ContextPath = _docker.DirectoryPath,
            SecretArguments = { ["TOKEN"] = "t0ken" },
            Secrets = { ["key"] = "s3cret" },
        };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _docker.CreateEngine().BuildImageAsync(options));

        // Assert
        Assert.Equal("Docker failed to build image 'orders-api': exit code 1.\n#5 0.2 login with *** and ***\nERROR: failed to solve", exception.Message);
        AssertNoFileIsLeft();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BuildImageAsync_CommandLeavesNoId_ThrowsAndSaysSo(bool leavesAnEmptyFile)
    {
        // Arrange
        var options = Options with { Tag = "orders-api:t0ken", SecretArguments = new Dictionary<string, string> { ["TOKEN"] = "t0ken" } };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => BuildAsync(options, beforeTheCommandEnds: idFile =>
        {
            if (leavesAnEmptyFile)
                File.WriteAllText(idFile, "");
            else
                File.Delete(idFile);
        }));

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.Equal("Docker failed to build image 'orders-api:***': the docker command ended without the id of the image.", exception.Message);
        AssertNoFileIsLeft();
    }

    // A virus scanner or an indexer holds a new file like this for a moment.
    [Fact(Skip = "Only on Windows an open file cannot be deleted.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task BuildImageAsync_IdFileCannotBeDeleted_ReturnsTheIdAndWritesToTheLog()
    {
        // Act
        var id = await BuildAsync(Options, idFile => _held = File.Open(idFile, FileMode.Open, FileAccess.Read, FileShare.Read));

        // Assert
        Assert.Equal("id of orders-api", id);
        Assert.StartsWith(
            $"The temporary directory '{Path.GetDirectoryName(_held!.Name)}' could not be deleted: ", _log.Last(), StringComparison.Ordinal);
    }

    [Fact(Skip = "Only on Windows an open file cannot be read.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task BuildImageAsync_IdFileCannotBeRead_ThrowsWithTheReason()
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => BuildAsync(Options, idFile => _held = File.Open(idFile, FileMode.Open, FileAccess.Read, FileShare.None)));

        // Assert
        Assert.StartsWith(
            "Docker failed to build image 'orders-api': the id of the image cannot be read: ", exception.Message, StringComparison.Ordinal);
        Assert.IsType<IOException>(exception.InnerException);
    }

    [Fact]
    public async Task BuildImageAsync_FailedBuildWhoseDirectoryCannotBeDeleted_ThrowsTheOutputOfTheBuild()
    {
        // Arrange
        _docker.With("error.txt", "ERROR: failed to solve\n").With("exit-code.txt", "1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => BuildAsync(Options, DeleteDirectory));

        // Assert
        Assert.Equal("Docker failed to build image 'orders-api': exit code 1.\nERROR: failed to solve", exception.Message);
        Assert.StartsWith("The temporary directory ", _log.Last(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildImageAsync_CancelledBuildWhoseDirectoryCannotBeDeleted_ThrowsOperationCanceled()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();

        // Act
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildAsync(
            Options,
            idFile =>
            {
                DeleteDirectory(idFile);
                cancellation.Cancel();
            },
            cancellation.Token));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.StartsWith("The temporary directory ", _log.Last(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisposeAsync_BuildRuns_StopsItAndLeavesNoFile()
    {
        // Arrange
        _docker.With("hang");
        var engine = _docker.CreateEngine();
        var build = engine.BuildImageAsync(Options);
        await _docker.WaitForItsProcessesAsync();

        // Act
        await engine.DisposeAsync();

        // Assert
        AssertNoFileIsLeft();
        var exception = await Assert.ThrowsAsync<DockerException>(() => build.WaitAsync(Eventually.Limit));
        Assert.Equal("Docker failed to build image 'orders-api': the connection was disposed.", exception.Message);
    }

    [Fact]
    public async Task DisposeAsync_CalledByTheLogOfABuild_EndsAndLeavesNoFile()
    {
        // Arrange
        DockerEngine? engine = null;
        var ended = false;
        engine = _docker.CreateEngine(new DockerEngineOptions
        {
            Log = _ =>
            {
                ended = engine!.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
                AssertNoFileIsLeft();
            },
        });

        // Act
        await engine.BuildImageAsync(Options);

        // Assert
        Assert.True(ended);
    }

    [Fact]
    public async Task BuildImageAsync_SeveralAtTheSameTime_EachHasItsOwnSecretAndId()
    {
        // Arrange
        await using var engine = _docker.CreateEngine();
        string[] tokens = ["first", "second", "third", "fourth"];

        // Act
        var images = await Task.WhenAll(tokens.Select(t => engine.BuildImageAsync(
            new ImageBuildOptions { Tag = t, ContextPath = _docker.DirectoryPath, SecretArguments = { ["TOKEN"] = t } })));

        // Assert
        Assert.Equal(tokens.Order(), _docker.Calls.Select(c => c.Environment["TOKEN"]).Order());
        Assert.All(_docker.Calls, c => Assert.Equal(c.Environment["TOKEN"], c.ArgumentAfter("--tag")));
        Assert.Equal(tokens.Select(t => $"id of {t}"), images.Select(i => i.Id));
    }

    // The program ends when it has written the id and the test has done something with its file.
    private async Task<string> BuildAsync(
        ImageBuildOptions options, Action<string> beforeTheCommandEnds, CancellationToken cancellationToken = default)
    {
        _docker.With("hang");
        var build = _docker.CreateEngine(new DockerEngineOptions { Log = _log.Enqueue }).BuildImageAsync(options, cancellationToken);
        await _docker.WaitForItsProcessesAsync();
        beforeTheCommandEnds(Assert.Single(_docker.Calls).ArgumentAfter("--iidfile"));
        _docker.StopHanging();
        return (await build).Id;
    }

    // Then the library cannot delete it any more, which works on every system.
    private static void DeleteDirectory(string idFile) => Directory.Delete(Path.GetDirectoryName(idFile)!, recursive: true);

    private void AssertNoFileIsLeft() =>
        Assert.False(Path.Exists(Path.GetDirectoryName(Assert.Single(_docker.Calls).ArgumentAfter("--iidfile"))));
}
