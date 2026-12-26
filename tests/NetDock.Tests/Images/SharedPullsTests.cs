using NetDock.Images;
using NetDock.Tests.Fakes;

using System.Collections.Concurrent;

namespace NetDock.Tests.Images;

public sealed class SharedPullsTests
{
    private readonly BlockingCollection<Pull> _started = [];
    private readonly SharedPulls _pulls;

    public SharedPullsTests() => _pulls = new SharedPulls((image, cancellationToken) =>
    {
        var pull = new Pull(image, cancellationToken);
        _started.Add(pull);
        return pull.End.Task;
    });

    [Fact]
    public async Task PullAsync_CallsForOneImage_ShareOnePull()
    {
        // Arrange
        var first = _pulls.PullAsync("redis", CancellationToken.None);
        var pull = NextPull();
        var second = _pulls.PullAsync("redis", CancellationToken.None);
        var other = _pulls.PullAsync("mongo", CancellationToken.None);
        var otherPull = NextPull();

        // Act
        pull.End.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal("redis", pull.Image);
        Assert.Equal("mongo", otherPull.Image);
        Assert.False(other.IsCompleted);
        Assert.Empty(_started);
        otherPull.End.SetResult();
        await other.WaitAsync(Eventually.Limit);
    }

    [Fact]
    public async Task PullAsync_AfterAFinishedPull_PullsAgain()
    {
        // Arrange
        var first = _pulls.PullAsync("redis", CancellationToken.None);
        NextPull().End.SetResult();
        await first.WaitAsync(Eventually.Limit);

        // Act
        var second = _pulls.PullAsync("redis", CancellationToken.None);

        // Assert
        NextPull().End.SetResult();
        await second.WaitAsync(Eventually.Limit);
    }

    [Fact]
    public async Task PullAsync_FailedPull_FailsForAllItsCallersAndIsForgotten()
    {
        // Arrange
        var failure = new DockerException("No such image");
        var first = _pulls.PullAsync("redis", CancellationToken.None);
        var second = _pulls.PullAsync("redis", CancellationToken.None);

        // Act
        NextPull().End.SetException(failure);

        // Assert
        Assert.Same(failure, await Assert.ThrowsAsync<DockerException>(() => first.WaitAsync(Eventually.Limit)));
        Assert.Same(failure, await Assert.ThrowsAsync<DockerException>(() => second.WaitAsync(Eventually.Limit)));
        var third = _pulls.PullAsync("redis", CancellationToken.None);
        NextPull().End.SetResult();
        await third.WaitAsync(Eventually.Limit);
    }

    [Fact]
    public async Task PullAsync_OneOfTwoCallersCancels_EndsOnlyItsWait()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var cancelled = _pulls.PullAsync("redis", cancellation.Token);
        var other = _pulls.PullAsync("redis", CancellationToken.None);
        var pull = NextPull();

        // Act
        cancellation.Cancel();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.False(pull.Token.IsCancellationRequested);
        pull.End.SetResult();
        await other.WaitAsync(Eventually.Limit);
    }

    [Fact]
    public async Task PullAsync_LastCallerCancels_StopsThePullAndWaitsForItsEnd()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var first = _pulls.PullAsync("redis", cancellation.Token);
        var second = _pulls.PullAsync("redis", cancellation.Token);
        var pull = NextPull();
        var stopped = new TaskCompletionSource();
        pull.Token.Register(stopped.SetResult);

        // Act
        cancellation.Cancel();

        // Assert
        await stopped.Task.WaitAsync(Eventually.Limit);
        Assert.False(first.IsCompleted && second.IsCompleted);
        pull.End.SetCanceled(pull.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Eventually.Limit));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(Eventually.Limit));
    }

    [Fact]
    public async Task PullAsync_WhileAnAbandonedPullStops_StartsANewOne()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var abandoned = _pulls.PullAsync("redis", cancellation.Token);
        var oldPull = NextPull();
        var stopped = new TaskCompletionSource();
        oldPull.Token.Register(stopped.SetResult);
        cancellation.Cancel();
        await stopped.Task.WaitAsync(Eventually.Limit);

        // Act
        var second = _pulls.PullAsync("redis", CancellationToken.None);
        var newPull = NextPull();
        oldPull.End.SetCanceled(oldPull.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned.WaitAsync(Eventually.Limit));
        var third = _pulls.PullAsync("redis", CancellationToken.None);

        // Assert
        Assert.False(newPull.Token.IsCancellationRequested);
        newPull.End.SetResult();
        await Task.WhenAll(second, third).WaitAsync(Eventually.Limit);
        Assert.Empty(_started);
    }

    [Fact]
    public async Task PullAsync_CancelledBefore_StartsNothing()
    {
        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _pulls.PullAsync("redis", new CancellationToken(canceled: true)));

        // Assert
        Assert.False(_started.TryTake(out _, TimeSpan.FromMilliseconds(100)));
    }

    private Pull NextPull() => _started.TryTake(out var pull, Eventually.Limit) ? pull : throw new TimeoutException("No pull was started.");

    // A started pull, which ends when the test says so.
    private sealed record Pull(string Image, CancellationToken Token)
    {
        public TaskCompletionSource End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
