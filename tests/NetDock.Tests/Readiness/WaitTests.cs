using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Readiness;

/// <summary>What all waits have in common.</summary>
public sealed class WaitTests
{
    // Between the last stop of the fake container and its last start.
    private const string EndOfTheLog = "?stdout=true&stderr=true&since=1777629601.623456700&tail=50";

    public static TheoryData<string> Checks => ["log", "line", "http", "port", "command", "healthy", "condition"];

    public static TheoryData<string> Waits => [.. Checks, "exit"];

    [Theory]
    [MemberData(nameof(Checks))]
    public async Task WaitFor_ContainerStops_FailsAtOnceWithExitCodeAndLog(string wait)
    {
        // Arrange
        var fake = Create(wait);
        fake.LogEnd = ["Starting", "No license"];

        // Act
        var waiting = StartWaiting(wait, fake.Container);
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        var running = !waiting.IsCompleted;
        fake.Exit(3);
        fake.EndLog();
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));

        // Assert
        Assert.True(running);
        Assert.Equal("db", exception.ContainerName);
        Assert.Equal(3, exception.ExitCode);
        Assert.False(exception.TimedOut);
        Assert.StartsWith(
            $"Container 'db' stopped with exit code 3 before it could {Goal(wait)}. The wait took ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("\nState: Exited, exit code 3", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith("\nEnd of its log:\nStarting\nNo license", exception.Message, StringComparison.Ordinal);
        Assert.Equal(EndOfTheLog, Assert.Single(fake.Engine.Requests, r => r.Path == "containers/c1/logs" && r.Query.Contains("tail=")).Query);
    }

    [Theory]
    [MemberData(nameof(Waits))]
    public async Task WaitFor_ContainerWasNeverStarted_SaysSoAtOnce(string wait)
    {
        // Arrange
        var fake = Create(wait);
        fake.NeverStart();

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => StartWaiting(wait, fake.Container).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Null(exception.ExitCode);
        Assert.False(exception.TimedOut);
        Assert.Equal($"Container 'db' was never started, so it cannot {Goal(wait)}.", exception.Message);
        Assert.Equal("GET containers/c1/json", Assert.Single(fake.Engine.Requests).ToString());
    }

    [Theory]
    [MemberData(nameof(Waits))]
    public async Task WaitFor_TimeIsUp_FailsWithStateAndLog(string wait)
    {
        // Arrange
        var fake = Create(wait);
        fake.LogEnd = ["Starting"];

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => StartWaiting(wait, fake.Container, TimeSpan.FromMilliseconds(200)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Null(exception.ExitCode);
        Assert.True(exception.TimedOut);
        Assert.StartsWith($"Container 'db' did not {Goal(wait)} within 0.2 s.\n", exception.Message, StringComparison.Ordinal);
        Assert.Contains("\nState: Running", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith("\nEnd of its log:\nStarting", exception.Message, StringComparison.Ordinal);
        Assert.Equal(EndOfTheLog, Assert.Single(fake.Engine.Requests, r => r.Path == "containers/c1/logs" && r.Query.Contains("tail=")).Query);
    }

    [Theory]
    [MemberData(nameof(Waits))]
    public async Task WaitFor_FirstRequestTakesTooLong_TimeIsUpAllTheSame(string wait)
    {
        // Arrange
        var fake = Create(wait);
        var inspect = fake.Inspect;
        fake.Inspect = cancellationToken =>
        {
            fake.Inspect = inspect;
            return FakeContainer.StaySilentAsync(cancellationToken);
        };

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => StartWaiting(wait, fake.Container, TimeSpan.FromMilliseconds(200)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.StartsWith($"Container 'db' did not {Goal(wait)} within 0.2 s.\n", exception.Message, StringComparison.Ordinal);
        Assert.Equal(EndOfTheLog, Assert.Single(fake.Engine.Requests, r => r.Path == "containers/c1/logs").Query);
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("log")]
    public async Task WaitFor_LongerThanTheRequestTimeout_GoesOn(string wait)
    {
        // Arrange
        var fake = new FakeContainer(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(500) });

        // Act
        var waiting = StartWaiting(wait, fake.Container);
        await Task.Delay(TimeSpan.FromSeconds(1));
        if (wait == "exit")
            fake.Exit(0);
        else
            await fake.WriteAsync("Ready\n");

        // Assert
        await waiting.WaitAsync(Eventually.Limit);
    }

    [Fact]
    public async Task WaitFor_InfiniteTimeout_HasNoLimit()
    {
        // Arrange
        var fake = new FakeContainer(new DockerEngineOptions { ReadinessTimeout = TimeSpan.FromMilliseconds(100) });

        // Act
        var waiting = fake.Container.WaitForExitAsync(Timeout.InfiniteTimeSpan);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        fake.Exit(3);

        // Assert
        Assert.Equal(3, await waiting.WaitAsync(Eventually.Limit));
    }

    [Fact]
    public async Task WaitFor_NoTimeout_TakesTheOneOfTheEngine()
    {
        // Arrange
        var fake = new FakeContainer(new DockerEngineOptions { ReadinessTimeout = TimeSpan.FromMilliseconds(150) });

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => fake.Container.WaitForLogAsync("Ready").WaitAsync(Eventually.Limit));

        // Assert
        Assert.StartsWith("Container 'db' did not write 'Ready' to its log within 0.15 s.", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Waits))]
    public async Task WaitFor_ImpossibleTimeout_ThrowsAndSendsNothing(string wait)
    {
        // Arrange
        var fake = Create(wait);

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>("timeout", () => StartWaiting(wait, fake.Container, TimeSpan.Zero));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("timeout", () => StartWaiting(wait, fake.Container, TimeSpan.FromSeconds(-1)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("timeout", () => StartWaiting(wait, fake.Container, TimeSpan.MaxValue));

        // Assert
        Assert.StartsWith(
            "The timeout has to be more than zero and at most 49 days, or Timeout.InfiniteTimeSpan.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(fake.Engine.Requests);
    }

    [Fact]
    public async Task WaitFor_NullArgument_FailsTheTaskAndNotTheCall()
    {
        // Arrange
        var container = new FakeContainer().Container;

        // Act
        var http = container.WaitForHttpAsync(80, null!);
        var condition = container.WaitUntilAsync(null!);

        // Assert
        await Assert.ThrowsAsync<ArgumentNullException>("path", () => http);
        await Assert.ThrowsAsync<ArgumentNullException>("condition", () => condition);
    }

    [Theory]
    [MemberData(nameof(Waits))]
    public async Task WaitFor_CallerCancels_ThrowsOperationCanceled(string wait)
    {
        // Arrange
        var fake = Create(wait);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        // Act
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => StartWaiting(wait, fake.Container, cancellationToken: cancellation.Token).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public async Task WaitFor_CallerCancels_AsksTheEngineNothingMore()
    {
        // Arrange
        var fake = new FakeContainer();
        using var cancellation = new CancellationTokenSource();

        // Act
        var waiting = fake.Container.WaitForLogAsync("Ready", cancellationToken: cancellation.Token);
        await Eventually.IsTrueAsync("the wait follows the log", () => fake.Engine.Requests.Count == 3);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        // Assert
        Assert.Equal(["containers/c1/json", "containers/c1/wait", "containers/c1/logs"], fake.Engine.Requests.Select(r => r.Path));
    }

    [Fact]
    public async Task WaitFor_CallerCancelsAfterTheTimeIsUp_ThrowsOperationCanceled()
    {
        // Arrange
        var fake = new FakeContainer();
        using var cancellation = new CancellationTokenSource();
        fake.ReadEnd = async cancellationToken =>
        {
            await cancellation.CancelAsync();
            return await FakeContainer.StaySilentAsync(cancellationToken);
        };

        // Act
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fake.Container.WaitForLogAsync("Ready", TimeSpan.FromMilliseconds(100), cancellation.Token).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public async Task WaitFor_AttemptFailsAfterTheWaitIsOver_LeavesNoUnobservedException()
    {
        // Arrange
        var isUnobserved = false;
        TaskScheduler.UnobservedTaskException += Note;

        // Act: .NET reports an exception that nobody has observed when it collects the task.
        var failure = await LeaveBehindAsync();
        await Eventually.IsTrueAsync("the failure is collected", () =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return !failure.IsAlive;
        });

        // Assert
        TaskScheduler.UnobservedTaskException -= Note;
        Assert.False(isUnobserved);

        void Note(object? sender, UnobservedTaskExceptionEventArgs unobserved) =>
            isUnobserved |= unobserved.Exception.InnerExceptions.Any(e => e.InnerException?.Message == "too late");

        static async Task<WeakReference> LeaveBehindAsync()
        {
            var fake = Create("healthy");
            var inspect = fake.Inspect;
            var inspections = 0;
            var attempt = new TaskCompletionSource<HttpResponseMessage>();
            fake.Inspect = cancellationToken => ++inspections == 2 ? attempt.Task : inspect(cancellationToken);
            var waiting = fake.Container.WaitForHealthyAsync();
            await Eventually.IsTrueAsync("the first attempt has begun", () => inspections == 2);
            fake.Exit(3);
            await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));
            var failure = new IOException("too late");
            attempt.SetException(failure);
            return new WeakReference(failure);
        }
    }

    [Theory]
    [MemberData(nameof(Waits))]
    public async Task WaitFor_EngineDoesNotKnowTheContainer_ThrowsItsAnswer(string wait)
    {
        // Arrange
        var fake = Create(wait);
        fake.Inspect = _ => Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.NotFound, """{"message":"No such container: c1"}"""));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => StartWaiting(wait, fake.Container).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
    }

    private static FakeContainer Create(string wait) => new()
    {
        Health = wait == "healthy" ? "starting" : null,
        Execute = () => new ExecuteResult(1, "", ""),
    };

    private static Task StartWaiting(
        string wait,
        DockerContainer container,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        wait switch
        {
            "log" => container.WaitForLogAsync("Ready", timeout, cancellationToken),
            "line" => container.WaitForLogAsync(l => l.Text == "Ready", timeout, cancellationToken),
            "http" => container.WaitForHttpAsync(80, "/health", timeout, cancellationToken: cancellationToken),
            "port" => container.WaitForPortAsync(80, timeout, cancellationToken),
            "command" => container.WaitForCommandAsync(["check"], timeout, cancellationToken: cancellationToken),
            "healthy" => container.WaitForHealthyAsync(timeout, cancellationToken),
            "condition" => container.WaitUntilAsync(_ => Task.FromResult(false), timeout, cancellationToken),
            _ => container.WaitForExitAsync(timeout, cancellationToken),
        };

    private static string Goal(string wait) => wait switch
    {
        "log" => "write 'Ready' to its log",
        "line" => "write the awaited line to its log",
        "http" => "answer GET /health on port 80 as expected",
        "port" => "listen on port 80",
        "command" => "run 'check' successfully",
        "healthy" => "become healthy",
        "condition" => "meet the condition",
        _ => "stop",
    };
}
