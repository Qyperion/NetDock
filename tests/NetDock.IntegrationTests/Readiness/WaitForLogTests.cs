using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

using System.Diagnostics;

namespace NetDock.IntegrationTests.Readiness;

public sealed class WaitForLogTests(EngineFixture docker)
{
    [Fact]
    public async Task WaitForLogAsync_SecondStart_DoesNotCountTheLineOfTheFirst()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "[ -f /ran ] && sleep 1; touch /ran; echo Ready to work; exec sleep 600");

        // Act
        await container.StartAsync();
        await container.WaitForLogAsync("Ready");
        await container.KillAsync();
        await container.StartAsync();
        await container.WaitForLogAsync("Ready");

        // Assert
        Assert.Equal("Ready to work\nReady to work", await DockerCommand.RunAsync("logs", container.Id));
    }

    [Fact]
    public async Task WaitForLogAsync_PredicateAfterASecondStart_GetsOnlyTheLinesOfThatStart()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "[ -f /ran ] && echo second run >&2 || echo first run; touch /ran; echo Ready; exec sleep 600");
        await container.WaitForLogAsync("Ready");
        await container.KillAsync();
        await container.StartAsync();
        var lines = new List<string>();

        // Act
        var ready = await container.WaitForLogAsync(line =>
        {
            lines.Add(line.Text);
            return lines.Count == 2;
        });

        // Assert
        Assert.Equal(["Ready", "second run"], lines.Order());
        Assert.Equal(lines[1], ready.Text);
    }

    [Fact]
    public async Task WaitForLogAsync_PredicateCountsAndTheContainerCrashes_CountsNoLineTwice()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "echo Ready; while [ ! -f /end ]; do sleep 0.1; done; echo No license; exit 3");
        var lines = new List<string>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Act
        var waiting = container.WaitForLogAsync(line =>
        {
            lines.Add(line.Text);
            first.TrySetResult();
            return lines.Count(l => l == "Ready") == 2;
        });
        await first.Task.WaitAsync(Eventually.Limit);
        await DockerCommand.RunAsync("exec", container.Id, "touch", "/end");
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting);

        // Assert
        Assert.Equal(["Ready", "No license"], lines);
        Assert.Equal(3, exception.ExitCode);
        Assert.False(exception.TimedOut);
    }

    [Fact]
    public async Task WaitForLogAsync_ContainerCrashes_FailsAtOnceAndTellsWhy()
    {
        // Arrange
        const string script = "[ -f /ran ] || { touch /ran; echo an old line; exit 0; }; echo Starting; sleep 1; echo No license >&2; exit 3";
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sh", "-c", script);
        await DockerCommand.RunAsync("wait", container.Id);
        await container.StartAsync();
        var watch = Stopwatch.StartNew();

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForLogAsync("Ready"));

        // Assert: the container runs for a second, and a wait that overlooks the crash goes on for a minute.
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 30);
        Assert.Equal(3, exception.ExitCode);
        Assert.False(exception.TimedOut);
        Assert.StartsWith(
            $"Container '{container.Name}' stopped with exit code 3 before it could write 'Ready' to its log. The wait took ",
            exception.Message,
            StringComparison.Ordinal);
        Assert.EndsWith(" s.\nState: Exited, exit code 3\nEnd of its log:\nStarting\nNo license", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForLogAsync_RestartPolicyStartsTheContainerAgain_FailsAtTheFirstEndAllTheSame()
    {
        // Arrange: the first run goes on until the wait watches the container and follows its log.
        _ = docker.Engine;
        using var opened = new SemaphoreSlim(0);
        await using var engine = await ConnectAsync(opened);
        await using var container = await DockerCommand.StartContainerAsync(
            engine, "--restart", "always", "alpine", "sh", "-c", "[ -f /ran ] && exec sleep 600; touch /ran; while [ ! -f /end ]; do sleep 0.1; done; exit 3");

        // Act
        var waiting = container.WaitForLogAsync("Ready");
        await opened.WaitAsync(Eventually.Limit);
        await opened.WaitAsync(Eventually.Limit);
        await DockerCommand.RunAsync("exec", container.Id, "touch", "/end");
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting);

        // Assert
        Assert.Equal(3, exception.ExitCode);
    }

    [Fact]
    public async Task WaitForLogAsync_SomebodyRemovesTheContainer_FailsWithItsExitCode()
    {
        // Arrange
        _ = docker.Engine;
        using var opened = new SemaphoreSlim(0);
        await using var engine = await ConnectAsync(opened);
        await using var container = await DockerCommand.StartContainerAsync(engine, "alpine", "sleep", "600");

        // Act
        var waiting = container.WaitForLogAsync("Ready");
        await opened.WaitAsync(Eventually.Limit);
        await opened.WaitAsync(Eventually.Limit);
        await container.RemoveAsync();
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting);

        // Assert
        Assert.Equal(137, exception.ExitCode);
    }

    [Fact]
    public async Task WaitForLogAsync_BeginsBetweenTwoRunsOfARestartPolicy_ReadsTheLogOfTheNextRun()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "--restart", "always", "alpine", "sh", "-c", "[ -f /ran ] || { touch /ran; exit 3; }; echo Ready; exec sleep 600");
        await Eventually.IsTrueAsync(
            "the first run has ended",
            async () => await DockerCommand.RunAsync("inspect", "--format", "{{.State.Restarting}} {{.RestartCount}}", container.Id) != "false 0");

        // Act & Assert
        await container.WaitForLogAsync("Ready");
    }

    [Fact]
    public async Task WaitForLogAsync_RunOfARestartPolicyEndsInsideALine_FindsTheTextThatTheNextRunAddsToIt()
    {
        // Arrange: the pause before each restart is longer than the one before it, 1.6 seconds before the fifth.
        const string script = "printf . >> /runs; [ $(wc -c < /runs) -gt 5 ] || { printf Crash; exit 3; }; echo Ready; exec sleep 600";
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "--restart", "always", "alpine", "sh", "-c", script);
        await Eventually.IsTrueAsync(
            "the fifth run has ended", async () => await DockerCommand.RunAsync("inspect", "--format", "{{.RestartCount}}", container.Id) == "5");

        // Act & Assert
        await Task.WhenAll(
            container.WaitForLogAsync("Ready"),
            container.WaitForLogAsync(line => line.Text.EndsWith("Ready", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("--tty")]
    [InlineData("--init")]
    public async Task WaitForLogAsync_TextIsTheLastWordOfAStoppedContainer_ReturnsAtOnce(string option)
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, option, "alpine", "echo", "All done");
        await DockerCommand.RunAsync("wait", container.Id);

        // Act & Assert
        await container.WaitForLogAsync("All done");
    }

    [Fact]
    public async Task WaitForLogAsync_TextNeverComes_FailsWhenTheTimeIsUp()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "for i in $(seq 60); do echo line $i; done; exec sleep 600");
        var watch = Stopwatch.StartNew();

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForLogAsync("Ready", TimeSpan.FromSeconds(1)));

        // Assert: the log that the wait follows stays open for ten minutes.
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.9, 30);
        Assert.True(exception.TimedOut);
        Assert.Null(exception.ExitCode);
        var last50 = string.Join('\n', Enumerable.Range(11, 50).Select(i => $"line {i}"));
        Assert.Equal(
            $"Container '{container.Name}' did not write 'Ready' to its log within 1 s.\nState: Running\nEnd of its log:\n{last50}", exception.Message);
    }

    [Fact]
    public async Task WaitForLogAsync_CallerCancels_EndsAtOnceAndLeavesTheContainerRunning()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var watch = Stopwatch.StartNew();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => container.WaitForLogAsync("Ready", cancellationToken: cancellation.Token));

        // Assert: without the cancellation the wait goes on for a minute.
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.2, 30);
        Assert.Equal("true", await DockerCommand.RunAsync("inspect", "--format", "{{.State.Running}}", container.Id));
    }

    [Fact]
    public async Task WaitForLogAsync_ContainerWasNeverStarted_FailsAtOnce()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(docker.Engine, "alpine", "echo", "Ready");

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForLogAsync("Ready"));

        // Assert
        Assert.Equal($"Container '{container.Name}' was never started, so it cannot write 'Ready' to its log.", exception.Message);
    }

    // The semaphore is released once when a wait watches the container and once when it follows the log.
    private static Task<DockerEngine> ConnectAsync(SemaphoreSlim opened) => DockerEngine.ConnectAsync(new DockerEngineOptions
    {
        Log = line =>
        {
            if (line.Contains("/wait?") || line.Contains("/logs?"))
                opened.Release();
        },
    });
}
