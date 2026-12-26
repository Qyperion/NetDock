using NetDock.Tests.Fakes;

using System.Collections.Concurrent;

namespace NetDock.Tests.Images;

public sealed class PullImageTests : IDisposable
{
    // The program takes its last argument for its directory, so the directory is also the name of the image.
    private readonly FakeDocker _docker = new();

    public void Dispose() => _docker.Dispose();

    [Fact]
    public async Task PullImageAsync_TwoCallsAtTheSameTime_ShareOneCommand()
    {
        // Arrange
        await using var engine = _docker.CreateEngine();

        // Act
        await Task.WhenAll(engine.PullImageAsync(_docker.DirectoryPath), engine.PullImageAsync(_docker.DirectoryPath));

        // Assert
        Assert.Equal(["pull", "--quiet", "--", _docker.DirectoryPath], Assert.Single(_docker.Calls).Arguments);
    }

    [Fact]
    public async Task PullImageAsync_FailedPull_ThrowsAndTheNextCallTriesAgain()
    {
        // Arrange
        await using var engine = _docker.CreateEngine();
        _docker.With("error.txt", "Error response from daemon: pull access denied\n").With("exit-code.txt", "1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => engine.PullImageAsync(_docker.DirectoryPath));
        _docker.With("exit-code.txt", "0");
        await engine.PullImageAsync(_docker.DirectoryPath);

        // Assert
        Assert.Equal(
            $"Docker failed to pull image '{_docker.DirectoryPath}': exit code 1.\nError response from daemon: pull access denied",
            exception.Message);
        Assert.Equal(2, _docker.Calls.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task PullImageAsync_NoImage_ThrowsWhenItIsAwaited(string? image)
    {
        // Act
        var pull = _docker.CreateEngine().PullImageAsync(image!);

        // Assert
        var exception = await Assert.ThrowsAnyAsync<ArgumentException>(() => pull);
        Assert.Equal("image", exception.ParamName);
        Assert.Empty(_docker.Calls);
    }

    [Fact]
    public async Task PullImageAsync_Cancelled_StopsTheCommand()
    {
        // Arrange
        _docker.With("hang");
        var log = new ConcurrentQueue<string>();
        await using var engine = _docker.CreateEngine(new DockerEngineOptions { Log = log.Enqueue });
        using var cancellation = new CancellationTokenSource();
        var pull = engine.PullImageAsync(_docker.DirectoryPath, cancellation.Token);
        await _docker.WaitForItsProcessesAsync();

        // Act
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pull.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Contains(" was cancelled (", Assert.Single(log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisposeAsync_TwoCallsWaitForOnePull_StopsItAndBothThrow()
    {
        // Arrange
        _docker.With("hang");
        var engine = _docker.CreateEngine();
        Task[] pulls = [engine.PullImageAsync(_docker.DirectoryPath), engine.PullImageAsync(_docker.DirectoryPath)];
        await _docker.WaitForItsProcessesAsync();

        // Act
        await engine.DisposeAsync();

        // Assert
        foreach (var pull in pulls.Append(engine.PullImageAsync(_docker.DirectoryPath)))
        {
            var exception = await Assert.ThrowsAsync<DockerException>(() => pull.WaitAsync(Eventually.Limit));
            Assert.Equal($"Docker failed to pull image '{_docker.DirectoryPath}': the connection was disposed.", exception.Message);
        }

        Assert.Single(_docker.Calls);
    }

    [Fact]
    public async Task PullImageAsync_CancelledBeforeTheEngineIsDisposed_ThrowsOperationCanceled()
    {
        // Arrange
        _docker.With("hang");
        var engine = _docker.CreateEngine();
        using var cancellation = new CancellationTokenSource();
        var pull = engine.PullImageAsync(_docker.DirectoryPath, cancellation.Token);
        await _docker.WaitForItsProcessesAsync();

        // Act
        cancellation.Cancel();
        await engine.DisposeAsync();

        // Assert
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pull.WaitAsync(Eventually.Limit));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public async Task PullImageAsync_EngineWithAnotherPuller_UsesIt()
    {
        // Arrange
        var puller = new FakeImagePuller();
        await using var engine = new FakeEngineHandler().CreateEngine(pullAsync: puller.PullAsync);

        // Act
        await engine.PullImageAsync("redis:alpine");

        // Assert
        Assert.Equal(["redis:alpine"], puller.Images);
    }
}
