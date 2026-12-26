using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

using System.Net;

namespace NetDock.IntegrationTests.Containers;

public sealed class ExecuteTests(EngineFixture docker)
{
    [Fact]
    public async Task ExecuteAsync_CommandThatFails_ReturnsBothOutputsAndTheExitCode()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        var result = await container.ExecuteAsync(["sh", "-c", "echo out; echo err >&2; exit 3"]);

        // Assert
        Assert.Equal(new ExecuteResult(3, "out\n", "err\n"), result);
    }

    [Fact]
    public async Task ExecuteAsync_LargeOutputsAtTheSameTime_AreComplete()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        var numbers = string.Concat(Enumerable.Range(1, 200_000).Select(i => $"{i}\n"));

        // Act
        var result = await container.ExecuteAsync(["sh", "-c", "seq 200000 & seq 200000 >&2; wait"]);

        // Assert
        Assert.Equal(0, result.ExitCode);
        Assert.True(numbers == result.Output, $"{result.Output.Length} of {numbers.Length} characters on standard output");
        Assert.True(numbers == result.Error, $"{result.Error.Length} of {numbers.Length} characters on standard error");
    }

    [Fact]
    public async Task ExecuteAsync_ArgumentsWithSpecialCharacters_ReachTheProgramUnchanged()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        string[] arguments = ["two words", "\"quotes\" 'too'", "$HOME `id` \\", "", "новий\nрядок", "--flag=*"];

        // Act
        var result = await container.ExecuteAsync(["printf", "[%s]", .. arguments]);

        // Assert
        Assert.Equal(string.Concat(arguments.Select(a => $"[{a}]")), result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_ProgramThatDoesNotExist_ReturnsTheExitCodeOfDocker()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        var result = await container.ExecuteAsync(["no-such-program"]);

        // Assert: the first one is that of older engines.
        Assert.InRange(result.ExitCode, 126, 127);
        Assert.Contains("no-such-program", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_AnotherUser_RunsTheCommand()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        var result = await container.ExecuteAsync(["id"], new() { User = "1234:5678" });

        // Assert
        Assert.StartsWith("uid=1234 gid=5678", result.EnsureSuccess().Output, StringComparison.Ordinal);
    }

    // Engines before 28.2 find it out only when the command starts, and then it is like a program that does not exist.
    [Fact]
    public async Task ExecuteAsync_UserWhomTheContainerDoesNotKnow_ThrowsOrReturnsTheExitCodeOfDocker()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        ExecuteResult? result = null;

        // Act
        var exception = await Record.ExceptionAsync(async () => result = await container.ExecuteAsync(["id"], new() { User = "no-such-user" }));

        // Assert
        if (result is null)
            Assert.NotNull(Assert.IsType<DockerException>(exception).StatusCode);
        else
            Assert.Equal(126, result.ExitCode);

        Assert.Contains("no-such-user", result?.Output ?? exception!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_AnotherDirectory_IsWhereTheCommandStarts()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        var result = await container.ExecuteAsync(["pwd"], new() { WorkingDirectory = "/var/lib" });

        // Assert
        Assert.Equal(new ExecuteResult(0, "/var/lib\n", ""), result);
    }

    [Fact]
    public async Task ExecuteAsync_Environment_IsAddedToThatOfTheContainer()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "--env", "GREETING=old", "--env", "KEPT=kept", "alpine", "sleep", "600");
        const string greeting = "a=b \"quoted\" $HOME\nнова";
        var options = new ExecuteOptions { Environment = { ["GREETING"] = greeting, ["EMPTY"] = "" } };

        // Act
        var result = await container.ExecuteAsync(["sh", "-c", "printf '%s|%s|%s' \"$GREETING\" \"$KEPT\" \"${EMPTY-not set}\""], options);

        // Assert
        Assert.Equal(new ExecuteResult(0, $"{greeting}|kept|", ""), result);
    }

    [Fact]
    public async Task ExecuteAsync_CommandThatClosesItsOutputs_IsWaitedFor()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        var result = await container.ExecuteAsync(["sh", "-c", "echo out; exec >&- 2>&-; sleep 1; exit 5"]);

        // Assert: there is no exit code before the end.
        Assert.Equal(new ExecuteResult(5, "out\n", ""), result);
    }

    [Fact]
    public async Task ExecuteAsync_Cancelled_LeavesTheCommandRunning()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        using var cancellation = new CancellationTokenSource();
        var execution = container.ExecuteAsync(["sleep", "599"], cancellationToken: cancellation.Token);
        await Eventually.IsTrueAsync("the command runs", IsRunningAsync);

        // Act
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(Eventually.Limit));

        // Assert
        Assert.True(await IsRunningAsync());

        async Task<bool> IsRunningAsync() => (await DockerCommand.RunAsync("top", container.Id)).Contains("sleep 599", StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_StoppedContainer_Throws()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        await container.KillAsync();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.ExecuteAsync(["true"]));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
    }
}
