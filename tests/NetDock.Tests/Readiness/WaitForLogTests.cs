using NetDock.Containers;
using NetDock.Logs;
using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Readiness;

public sealed class WaitForLogTests
{
    private readonly FakeContainer _fake = new();

    public static TheoryData<Exception> Failures =>
    [
        new InvalidOperationException("thrown by the predicate"),
        new OperationCanceledException("thrown by the predicate"),
        // Like that of an engine which refuses the log because somebody removes the container.
        new DockerException("thrown by the predicate") { StatusCode = HttpStatusCode.NotFound },
    ];

    [Fact]
    public async Task WaitForLogAsync_TextAppears_ReturnsItsLineAndClosesItsConnections()
    {
        // Arrange
        await _fake.WriteAsync("Starting\n");

        // Act
        var waiting = _fake.Container.WaitForLogAsync("accept connections");
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        var early = waiting.IsCompleted;
        await _fake.WriteAsync("Ready to acc");
        await _fake.WriteAsync("ept connections tcp\n");
        var line = await waiting.WaitAsync(Eventually.Limit);

        // Assert
        Assert.False(early);
        Assert.Equal(new LogLine(LogSource.Output, "Ready to accept connections tcp"), line);
        Assert.True(await _fake.IsLogClosedAsync());
        Assert.True(await _fake.IsWatchClosedAsync());
    }

    [Fact]
    public async Task WaitForLogAsync_TextOnStandardError_Counts()
    {
        // Arrange
        await _fake.WriteAsync("Ready\n", LogSource.Error);

        // Act
        var line = await _fake.Container.WaitForLogAsync("Ready").WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(new LogLine(LogSource.Error, "Ready"), line);
    }

    [Fact]
    public async Task WaitForLogAsync_EndIsToldAfterTheNextRunHasBegun_FailsAtOnce()
    {
        // Arrange
        var waiting = _fake.Container.WaitForLogAsync("Ready");
        _fake.EndLog();
        await WaitForLogRequestsAsync(2);

        // Act
        _fake.EndWatch("""{"StatusCode":3}""");
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(3, exception.ExitCode);
    }

    [Fact]
    public async Task WaitForLogAsync_ContainerStopsBeforeItsLastLinesAreRead_StillFindsTheText()
    {
        // Arrange: the log that the wait follows never gets to the end.
        _fake.LogEnd = ["All done"];
        _fake.Exit(0);

        // Act
        var line = await _fake.Container.WaitForLogAsync("done").WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(new LogLine(LogSource.Output, "All done"), line);
    }

    // The container started at 1777629602.1234567. The last one had stopped before the engine took note of that.
    [Theory]
    [InlineData("running", FakeContainer.Never, "")]
    [InlineData("running", "2026-05-01T10:00:01.123456789Z", "&since=1777629601.623456700")]
    [InlineData("paused", "2026-05-01T10:00:01.123456789Z", "&since=1777629601.623456700")]
    [InlineData("exited", "2026-05-01T10:00:03Z", "&since=1777629602.073456700")]
    [InlineData("exited", "2026-05-01T10:00:02.123Z", "&since=1777629602.073000000")]
    public async Task WaitForLogAsync_LastStop_TellsWhereTheLogOfTheLastStartBegins(string status, string finishedAt, string since)
    {
        // Arrange
        _fake.Status = status;
        _fake.FinishedAt = finishedAt;
        await _fake.WriteAsync("Ready\n");

        // Act
        await _fake.Container.WaitForLogAsync("Ready").WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(
            $"?stdout=true&stderr=true&follow=true{since}", Assert.Single(_fake.Engine.Requests, r => r.Path == "containers/c1/logs").Query);
    }

    // The next run goes on in a line without a line break, and a log driver that rotates the log removes old lines.
    [Theory]
    [InlineData("Crash\n", "Crash\nReady\n")]
    [InlineData("Crash", "CrashReady\n")]
    [InlineData("Starting\nCrash\n", "Ready\n")]
    public async Task WaitForLogAsync_BeginsBetweenTwoRuns_ReadsTheLogOfTheNextRun(string log, string nextLog)
    {
        // Arrange
        await _fake.WriteAsync(log);
        _fake.EndLog();
        await _fake.WriteAsync(nextLog);

        // Act
        var line = await _fake.Container.WaitForLogAsync("Ready").WaitAsync(Eventually.Limit);

        // Assert
        Assert.EndsWith("Ready", line.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForLogAsync_TextWithAnotherCase_DoesNotCount()
    {
        // Arrange
        await _fake.WriteAsync("READY\nready\n");
        _fake.Exit(0);
        _fake.EndLog();

        // Act & Assert
        await Assert.ThrowsAsync<ContainerNotReadyException>(() => _fake.Container.WaitForLogAsync("Ready").WaitAsync(Eventually.Limit));
    }

    [Fact]
    public async Task WaitForLogAsync_ConnectionBreaks_ThrowsAtOnce()
    {
        // Arrange
        _fake.BreakLog(new IOException("The pipe is broken."));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _fake.Container.WaitForLogAsync("Ready").WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal("Docker failed to read the log of container 'db': The pipe is broken.", exception.Message);
    }

    // A carriage return is no line break: a progress bar has it inside its line.
    [Fact]
    public async Task WaitForLogAsync_LineBreakInTheText_ThrowsAndSendsNothing()
    {
        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("text", () => _fake.Container.WaitForLogAsync("Ready\nto work").WaitAsync(Eventually.Limit));
        await _fake.WriteAsync("10%\r20%\n");
        var requests = _fake.Engine.Requests.Count;
        await _fake.Container.WaitForLogAsync("%\r2").WaitAsync(Eventually.Limit);

        // Assert
        Assert.StartsWith("The text has a line break in it, and no line of the log has one.", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task WaitForLogAsync_SomebodyRemovesTheContainer_FailsWithItsExitCode(HttpStatusCode refusal)
    {
        // Arrange
        _fake.LogRefusal = refusal;
        _fake.Exit(137);

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => _fake.Container.WaitForLogAsync("Ready").WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(137, exception.ExitCode);
        Assert.Contains("\nLast attempt: Docker failed to read the log of container 'db': no log\n", exception.Message, StringComparison.Ordinal);
    }

    // As it does when somebody tries to remove a container that runs.
    [Fact]
    public async Task WaitForLogAsync_EngineRefusesTheLogForAMoment_AsksAgain()
    {
        // Arrange
        await _fake.WriteAsync("Ready\n");
        _fake.LogRefusal = HttpStatusCode.Conflict;

        // Act
        var waiting = _fake.Container.WaitForLogAsync("Ready");
        await WaitForLogRequestsAsync(1);
        _fake.LogRefusal = null;

        // Assert
        Assert.Equal("Ready", (await waiting.WaitAsync(Eventually.Limit)).Text);
    }

    [Fact]
    public async Task WaitForLogAsync_LogThatNobodyCanRead_ThrowsAtOnce()
    {
        // Arrange
        _fake.LogRefusal = HttpStatusCode.NotImplemented;

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _fake.Container.WaitForLogAsync("Ready").WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(HttpStatusCode.NotImplemented, exception.StatusCode);
    }

    [Fact]
    public async Task WaitForLogAsync_Predicate_GetsEveryLineInOrderUntilItReturnsTrue()
    {
        // Arrange
        await _fake.WriteAsync("ready\n");
        await _fake.WriteAsync("no license\n", LogSource.Error);
        await _fake.WriteAsync("ready\nstill ready\n");
        var lines = new List<LogLine>();

        // Act
        var line = await _fake.Container.WaitForLogAsync(l =>
        {
            lines.Add(l);
            return lines.Count(o => o.Text == "ready") == 2;
        }).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal([new(LogSource.Output, "ready"), new(LogSource.Error, "no license"), new(LogSource.Output, "ready")], lines);
        Assert.Same(lines[^1], line);
        Assert.True(await _fake.IsLogClosedAsync());
        Assert.True(await _fake.IsWatchClosedAsync());
    }

    // The log is read again when the container stops and between two runs.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitForLogAsync_LogIsReadAgain_PredicateDoesNotGetTheSameLinesTwice(bool stops)
    {
        // Arrange
        _fake.LogEnd = ["ready", "crash"];
        await _fake.WriteAsync("ready\n");
        var lines = new List<string>();
        var first = new TaskCompletionSource();

        // Act
        var waiting = _fake.Container.WaitForLogAsync(line =>
        {
            lines.Add(line.Text);
            first.TrySetResult();
            return lines.Count(l => l == "ready") == 2;
        });
        await first.Task.WaitAsync(Eventually.Limit);
        if (!stops)
        {
            _fake.EndLog();
            await _fake.WriteAsync("ready\ncrash\n");
            _fake.EndLog();
            await WaitForLogRequestsAsync(3);
        }

        _fake.Exit(3);
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(["ready", "crash"], lines);
        Assert.Equal(3, exception.ExitCode);
        Assert.StartsWith(
            "Container 'db' stopped with exit code 3 before it could write the awaited line to its log. ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForLogAsync_RunsEndInsideALine_PredicateGetsItAgainOnlyWhenItHasGrown()
    {
        // Arrange: the second reading comes before the next run, and the last run begins with a line break.
        string[] logs = ["Start\nCrash", "Start\nCrash", "Start\nCrashStart\nCrash", "Start\nCrashStart\nCrash\nReady\n"];
        foreach (var log in logs)
        {
            await _fake.WriteAsync(log);
            _fake.EndLog();
        }

        var lines = new List<string>();

        // Act
        await _fake.Container.WaitForLogAsync(line =>
        {
            lines.Add(line.Text);
            return line.Text == "Ready";
        }).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(["Start", "Crash", "CrashStart", "Crash", "Ready"], lines);
    }

    // An unfinished line comes after all others, so the next reading has the new lines of the other source before it.
    [Fact]
    public async Task WaitForLogAsync_OtherSourceWritesAfterAnUnfinishedLine_PredicateGetsEveryLineOnce()
    {
        // Arrange
        await _fake.WriteAsync("Start\nCrash");
        _fake.EndLog();
        await _fake.WriteAsync("Start\nCrash");
        await _fake.WriteAsync("no license\n", LogSource.Error);
        _fake.EndLog();
        await _fake.WriteAsync("Start\nCrash");
        await _fake.WriteAsync("no license\n", LogSource.Error);
        await _fake.WriteAsync("Ready\n");
        var lines = new List<LogLine>();

        // Act
        await _fake.Container.WaitForLogAsync(line =>
        {
            lines.Add(line);
            return line.Text.EndsWith("Ready", StringComparison.Ordinal);
        }).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(
            [
                new(LogSource.Output, "Start"),
                new(LogSource.Output, "Crash"),
                new(LogSource.Error, "no license"),
                new(LogSource.Output, "CrashReady"),
            ],
            lines);
    }

    [Fact]
    public async Task WaitForLogAsync_NextRunIsShorterThanThePauseBetweenTwoReadings_PredicateGetsItsLines()
    {
        // Arrange
        await _fake.WriteAsync("Crash");
        _fake.EndLog();
        _fake.LogEnd = ["CrashStart", "All done"];
        var lines = new List<string>();

        // Act: the unfinished line comes when the first reading ends.
        await _fake.Container.WaitForLogAsync(line =>
        {
            lines.Add(line.Text);
            if (line.Text == "Crash")
                _fake.Exit(0);

            return line.Text == "All done";
        }).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(["Crash", "CrashStart", "All done"], lines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitForLogAsync_ContainerStopsWhilePredicateLooksAtALine_ItsAnswerCounts(bool throws)
    {
        // Arrange
        _fake.LogEnd = ["Ready"];
        var failure = new InvalidOperationException("thrown by the predicate");
        var calls = 0;
        using var again = new ManualResetEventSlim();

        // Act
        var waiting = _fake.Container.WaitForLogAsync(_ =>
        {
            if (Interlocked.Increment(ref calls) > 1)
            {
                again.Set();
                return false;
            }

            // Time for a second call, which there must not be.
            _fake.Exit(0);
            again.Wait(TimeSpan.FromMilliseconds(300));
            return throws ? throw failure : true;
        });
        await _fake.WriteAsync("Ready\n");
        var outcome = await Record.ExceptionAsync(() => waiting.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Same(throws ? failure : null, outcome);
        Assert.Equal(1, calls);
    }

    [Theory]
    [MemberData(nameof(Failures), DisableDiscoveryEnumeration = true)]
    public async Task WaitForLogAsync_PredicateThrows_CallerGetsTheException(Exception failure)
    {
        // Arrange
        await _fake.WriteAsync("Ready\n");

        // Act
        var exception = await Record.ExceptionAsync(() => _fake.Container.WaitForLogAsync(_ => throw failure).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Same(failure, exception);
        Assert.True(await _fake.IsWatchClosedAsync());
    }

    private Task WaitForLogRequestsAsync(int count) => Eventually.IsTrueAsync(
        $"the wait has asked {count} times for the log", () => _fake.Engine.Requests.Count(r => r.Path == "containers/c1/logs") >= count);
}
