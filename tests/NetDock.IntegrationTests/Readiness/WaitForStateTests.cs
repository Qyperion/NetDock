using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

namespace NetDock.IntegrationTests.Readiness;

public sealed class WaitForStateTests(EngineFixture docker)
{
    [Fact]
    public async Task WaitForHealthyAsync_HealthCheckPassesLater_Returns()
    {
        // Arrange
        string[] healthCheck = ["--health-cmd", "test -f /healthy", "--health-interval", "500ms"];
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, [.. healthCheck, "alpine", "sh", "-c", "sleep 1; touch /healthy; exec sleep 600"]);

        // Act
        await container.WaitForHealthyAsync();

        // Assert
        Assert.Equal("healthy", await DockerCommand.RunAsync("inspect", "--format", "{{.State.Health.Status}}", container.Id));
    }

    [Fact]
    public async Task WaitForHealthyAsync_HealthCheckKeepsFailing_TellsWhatItPrinted()
    {
        // Arrange
        string[] healthCheck = ["--health-cmd", "echo no database at db:5432; exit 1", "--health-interval", "100ms"];
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, [.. healthCheck, "alpine", "sleep", "600"]);
        await Eventually.IsTrueAsync(
            "the first health check has ended",
            async () => await DockerCommand.RunAsync("inspect", "--format", "{{len .State.Health.Log}}", container.Id) != "0");

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForHealthyAsync(TimeSpan.FromMilliseconds(300)));

        // Assert
        Assert.Contains("\nLast health check, exit code 1: no database at db:5432\n", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForHealthyAsync_ContainerWithoutAHealthCheck_ThrowsAtOnce()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.WaitForHealthyAsync());

        // Assert
        Assert.Equal($"Container '{container.Name}' has no health check.", exception.Message);
    }

    [Fact]
    public async Task WaitForHealthyAsync_PausedContainer_WaitsUntilItGoesOn()
    {
        // Arrange: paused long before the first check, because Docker Engine 23 can hang when one starts at the same moment.
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "--health-cmd", "true", "--health-interval", "1s", "alpine", "sleep", "600");
        await container.PauseAsync();

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForHealthyAsync(TimeSpan.FromMilliseconds(300)));
        await container.UnpauseAsync();
        await container.WaitForHealthyAsync();

        // Assert
        Assert.Contains("\nState: Paused, health check Unhealthy\n", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForExitAsync_RunningAndStoppedContainer_ReturnsTheExitCode()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sh", "-c", "sleep 0.5; exit 7");

        // Act
        var whileRunning = await container.WaitForExitAsync();
        var afterwards = await container.WaitForExitAsync();

        // Assert
        Assert.Equal(7, whileRunning);
        Assert.Equal(7, afterwards);
        Assert.Equal("exited 7", await DockerCommand.RunAsync("inspect", "--format", "{{.State.Status}} {{.State.ExitCode}}", container.Id));
    }

    [Fact]
    public async Task WaitForExitAsync_ContainerThatKeepsRunning_FailsWhenTheTimeIsUp()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForExitAsync(TimeSpan.FromMilliseconds(300)));

        // Assert
        Assert.Equal($"Container '{container.Name}' did not stop within 0.3 s.\nState: Running\nIts log is empty.", exception.Message);
    }

    [Fact]
    public async Task WaitForExitAsync_PausedContainer_DoesNotTakeItForStopped()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        await container.PauseAsync();

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForExitAsync(TimeSpan.FromMilliseconds(300)));

        // Assert
        Assert.Equal($"Container '{container.Name}' did not stop within 0.3 s.\nState: Paused\nIts log is empty.", exception.Message);
    }

    [Fact]
    public async Task WaitForExitAsync_ContainerWasNeverStarted_DoesNotTakeItForASuccess()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(docker.Engine, "alpine", "true");

        // Act & Assert
        await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForExitAsync());
    }

    [Fact]
    public async Task WaitForLogAsync_MemoryIsUsedUp_SaysSo()
    {
        // Arrange: not its first process, because before containerd 2.3 the engine can hear of the end before the reason.
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "--memory", "16m", "--memory-swap", "16m", "alpine", "sh", "-c", "tail /dev/zero; sleep 1; exit 3");

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => container.WaitForLogAsync("never"));

        // Assert
        Assert.Contains(
            "\nState: Exited, exit code 3, a process was killed because the memory was used up\n", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForCommandAsync_CommandSucceedsLater_ReturnsWhatItHasPrinted()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "sleep 1; echo token > /new; mv /new /ready; exec sleep 600");

        // Act
        var result = await container.WaitForCommandAsync(["cat", "/ready"]);

        // Assert
        Assert.Equal(new ExecuteResult(0, "token\n", ""), result);
    }

    [Fact]
    public async Task WaitForCommandAsync_ContainerHasNoSuchProgram_ThrowsAtOnce()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        var byName = await Assert.ThrowsAsync<DockerException>(() => container.WaitForCommandAsync(["pg_isready"]));
        var byPath = await Assert.ThrowsAsync<DockerException>(() => container.WaitForCommandAsync(["/opt/pg_isready"]));
        var asLine = await Assert.ThrowsAsync<DockerException>(() => container.WaitForCommandAsync(["pg_isready --host \"localhost\""]));

        // Assert
        Assert.Contains("executable file not found in $PATH", byName.Message, StringComparison.Ordinal);
        Assert.Contains("no such file or directory", byPath.Message, StringComparison.Ordinal);
        Assert.Contains("executable file not found in $PATH", asLine.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitUntilAsync_CheckInsideTheContainer_IsRepeatedUntilItSucceeds()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        var exitCodes = new List<int>();

        // Act
        await container.WaitUntilAsync(async cancellationToken =>
        {
            var result = await container.ExecuteAsync(["test", "-f", "/ready"], cancellationToken: cancellationToken);
            exitCodes.Add(result.ExitCode);
            if (exitCodes.Count == 2)
                await DockerCommand.RunAsync("exec", container.Id, "touch", "/ready");

            return result.ExitCode == 0;
        });

        // Assert
        Assert.Equal([1, 1, 0], exitCodes);
    }

    [Fact]
    public async Task WaitUntilAsync_ContainerIsRemovedMeanwhile_FailsAtOnce()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        var waiting = container.WaitUntilAsync(_ => Task.FromResult(false));
        await DockerCommand.RunAsync("rm", "--force", container.Id);
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(137, exception.ExitCode);
        Assert.StartsWith(
            $"Container '{container.Name}' stopped with exit code 137 before it could meet the condition.", exception.Message, StringComparison.Ordinal);
    }
}
