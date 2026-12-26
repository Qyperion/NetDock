using NetDock.Containers;
using NetDock.Tests.Fakes;

namespace NetDock.Tests.Readiness;

/// <summary>What a failed wait tells about the container.</summary>
public sealed class WaitReportTests
{
    [Theory]
    [InlineData("""{"Start":"2026-05-01T10:00:04Z","ExitCode":1,"Output":"no database\nat db:5432\n"}""", "Last health check, exit code 1: no database\nat db:5432\n")]
    [InlineData("""{"Start":"2026-05-01T10:00:04Z","ExitCode":1,"Output":""}""", "Last health check, exit code 1, no output\n")]
    [InlineData("""{"Start":"2026-05-01T10:00:00Z","ExitCode":137,"Output":"of the run before"}""", "")]
    public async Task Report_LastHealthCheckOfThisRun_IsInTheMessage(string lastCheck, string expected)
    {
        // Arrange
        var fake = new FakeContainer
        {
            Health = "unhealthy",
            HealthLog = $$"""[{"Start":"2026-05-01T09:59:59Z","ExitCode":0,"Output":"an older one"},{{lastCheck}}]""",
        };

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => fake.Container.WaitForHealthyAsync(TimeSpan.FromMilliseconds(100)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.EndsWith($"\nState: Running, health check Unhealthy\n{expected}Its log is empty.", exception.Message, StringComparison.Ordinal);
    }

    // The exit code alone is that of every killed process.
    [Fact]
    public async Task Report_MemoryWasUsedUp_SaysSo()
    {
        // Arrange
        var fake = new FakeContainer { IsOutOfMemory = true };
        fake.Exit(137);

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => fake.Container.WaitUntilAsync(_ => Task.FromResult(false)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.EndsWith(
            "\nState: Exited, exit code 137, a process was killed because the memory was used up\nIts log is empty.",
            exception.Message,
            StringComparison.Ordinal);
    }

    // For example a child of the server.
    [Theory]
    [InlineData("running", true, "Running, a process was killed because the memory was used up")]
    [InlineData("running", false, "Running")]
    [InlineData("paused", false, "Paused")]
    [InlineData("restarting", false, "Restarting, a process was killed because the memory was used up")]
    [InlineData("exited", false, "Exited, exit code 0, a process was killed because the memory was used up")]
    public async Task Report_MemoryWasUsedUp_SaysSoOnlyIfItWasInTheLastRun(string status, bool clearsOutOfMemory, string expected)
    {
        // Arrange
        var fake = new FakeContainer(clearsOutOfMemory: clearsOutOfMemory) { IsOutOfMemory = true, Status = status };

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => fake.Container.WaitUntilAsync(_ => Task.FromResult(false), TimeSpan.FromMilliseconds(100)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.EndsWith($"\nState: {expected}\nIts log is empty.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_LogCannotBeRead_StillTellsTheFailure()
    {
        // Arrange
        var fake = new FakeContainer { ReadEnd = _ => FakeContainer.RefuseAsync("The log driver cannot read") };
        fake.Exit(3);

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => fake.Container.WaitUntilAsync(_ => Task.FromResult(false)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(3, exception.ExitCode);
        Assert.StartsWith("Container 'db' stopped with exit code 3 before it could meet the condition.", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            "\nState: Exited, exit code 3\nThe rest is unknown: Docker failed to read the log of container 'db': The log driver cannot read",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_LogNeverComes_StillTellsTheFailure()
    {
        // Arrange
        var fake = new FakeContainer(reportTimeout: TimeSpan.FromSeconds(0.5)) { ReadEnd = FakeContainer.StaySilentAsync };
        fake.Exit(3);

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => fake.Container.WaitUntilAsync(_ => Task.FromResult(false)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(3, exception.ExitCode);
        Assert.EndsWith("\nState: Exited, exit code 3\nThe rest is unknown: no answer within 0.5 s.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_ContainerWroteNothing_SaysSo()
    {
        // Arrange
        var fake = new FakeContainer();
        fake.Exit(0);

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => fake.Container.WaitUntilAsync(_ => Task.FromResult(false)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.EndsWith("\nState: Exited, exit code 0\nIts log is empty.", exception.Message, StringComparison.Ordinal);
    }
}
