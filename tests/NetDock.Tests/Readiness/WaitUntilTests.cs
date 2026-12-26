using NetDock.Containers;
using NetDock.Tests.Fakes;

namespace NetDock.Tests.Readiness;

public sealed class WaitUntilTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(100);

    // Leaves enough time for a first check, also on a busy machine.
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(3);

    private readonly FakeContainer _fake = new();

    [Fact]
    public async Task WaitUntilAsync_CheckSucceedsLater_ReturnsAndCancelsItsToken()
    {
        // Arrange
        var checks = 0;
        CancellationToken token = default;

        // Act
        await _fake.Container.WaitUntilAsync(async cancellationToken =>
        {
            token = cancellationToken;
            await Task.Yield();
            return ++checks == 3;
        }).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(3, checks);
        Assert.True(token.IsCancellationRequested);
        Assert.True(await _fake.IsWatchClosedAsync());
    }

    [Fact]
    public async Task WaitUntilAsync_ContainerHasAlreadyStopped_ChecksOnce()
    {
        // Arrange: the engine tells it only when the check is over.
        _fake.Status = "exited";
        var checks = 0;

        // Act
        await _fake.Container.WaitUntilAsync(_ => Task.FromResult(++checks > 0)).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(1, checks);
    }

    // As the Open of a database driver does, and the OpenAsync of some.
    [Fact]
    public async Task WaitUntilAsync_CheckBlocksItsThread_StillEndsWhenTheContainerStops()
    {
        // Arrange
        using var isOver = new ManualResetEventSlim();

        // Act
        var waiting = _fake.Container.WaitUntilAsync(_ =>
        {
            _fake.Exit(3);
            isOver.Wait(Eventually.Limit);
            return Task.FromResult(true);
        });
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));
        isOver.Set();

        // Assert
        Assert.Equal(3, exception.ExitCode);
    }

    // A few checks that block would take the whole thread pool of a small machine, and the time limit needs it, too.
    [Fact]
    public async Task WaitUntilAsync_Check_HasAThreadOfItsOwn()
    {
        // Arrange
        var isOfThePool = true;

        // Act
        await _fake.Container.WaitUntilAsync(_ =>
        {
            isOfThePool = Thread.CurrentThread.IsThreadPoolThread;
            return Task.FromResult(true);
        }).WaitAsync(Eventually.Limit);

        // Assert
        Assert.False(isOfThePool);
    }

    [Fact]
    public async Task WaitUntilAsync_CheckLeavesAnAttachedTaskBehind_DoesNotWaitForIt()
    {
        // Arrange
        using var isOver = new ManualResetEventSlim();

        // Act & Assert
        await _fake.Container.WaitUntilAsync(token =>
        {
            Task.Factory.StartNew(() => isOver.Wait(Eventually.Limit), CancellationToken.None, TaskCreationOptions.AttachedToParent, TaskScheduler.Default);
            return Task.FromResult(true);
        }, Long).WaitAsync(Eventually.Limit);
        isOver.Set();
    }

    [Fact]
    public async Task WaitUntilAsync_CheckThrowsAtFirst_IsRepeatedUntilItSucceeds()
    {
        // Arrange: the second one is what an HTTP client throws when its own time is up.
        var failures = new Queue<Exception>([new InvalidOperationException("refused"), new TaskCanceledException("no answer")]);

        // Act
        await _fake.Container.WaitUntilAsync(async _ =>
        {
            await Task.Yield();
            return failures.TryDequeue(out var failure) ? throw failure : true;
        }).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Empty(failures);
    }

    [Fact]
    public async Task WaitUntilAsync_ContainerStopsWhileTheCheckFails_TellsTheLastFailure()
    {
        // Arrange
        var failure = new InvalidOperationException("no database at db:5432");
        var checks = 0;

        // Act
        var waiting = _fake.Container.WaitUntilAsync(_ =>
        {
            if (++checks == 2)
                _fake.Exit(3);

            throw failure;
        });
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Contains("\nLast attempt: no database at db:5432\nState: ", exception.Message, StringComparison.Ordinal);
        Assert.Same(failure, exception.InnerException);
    }

    [Fact]
    public async Task WaitUntilAsync_LastCheckDoesNotThrow_TellsNoFailureOfAnEarlierOne()
    {
        // Arrange
        var checks = 0;

        // Act
        var waiting = _fake.Container.WaitUntilAsync(_ =>
        {
            if (++checks == 3)
                _fake.Exit(3);

            return checks == 1 ? throw new InvalidOperationException("refused") : Task.FromResult(false);
        });
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));

        // Assert
        Assert.DoesNotContain("Last attempt", exception.Message, StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitUntilAsync_CheckIgnoresItsToken_IsLeftBehind(bool stops)
    {
        // Arrange
        var never = new TaskCompletionSource<bool>();
        if (stops)
            _fake.Exit(3);

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => _fake.Container.WaitUntilAsync(_ => never.Task, stops ? null : Short).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(stops ? 3 : null, exception.ExitCode);
    }

    [Fact]
    public async Task WaitUntilAsync_CheckFailsBecauseTheTimeIsUp_TellsTheOneBefore()
    {
        // Arrange
        var failure = new InvalidOperationException("refused");
        var checks = 0;

        // Act
        var waiting = _fake.Container.WaitUntilAsync(cancellationToken =>
        {
            if (++checks == 1)
                throw failure;

            // Fails before the wait leaves it behind: who registers last hears of a cancellation first, and by now the wait has.
            Thread.Sleep(100);
            var aborted = new TaskCompletionSource<bool>();
            cancellationToken.Register(() => aborted.SetException(new InvalidOperationException("aborted")));
            return aborted.Task;
        }, Long);
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));

        // Assert
        Assert.StartsWith(
            "Container 'db' did not meet the condition within 3 s.\nLast attempt: refused\nState: ", exception.Message, StringComparison.Ordinal);
        Assert.Same(failure, exception.InnerException);
        Assert.True(exception.TimedOut);
    }

    [Fact]
    public async Task WaitUntilAsync_WatchBreaks_Throws()
    {
        // Arrange
        _fake.EndWatch("");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _fake.Container.WaitUntilAsync(_ => Task.FromResult(false)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.StartsWith("Docker failed to watch container 'db': ", exception.Message, StringComparison.Ordinal);
    }
}
