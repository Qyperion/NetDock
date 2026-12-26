using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Readiness;

public sealed class WaitForCommandTests
{
    private const string NotAtTheMoment =
        "OCI runtime exec failed: exec failed: unable to create new parent process: namespace path: lstat /proc/42/ns/ipc: no such file or directory\r\n";

    private static readonly string[] Command = ["pg_isready", "--host", "localhost"];

    private readonly FakeContainer _fake = new();

    [Fact]
    public async Task WaitForCommandAsync_CommandSucceedsLater_RepeatsItUntilItDoes()
    {
        // Arrange
        var success = new ExecuteResult(0, "accepting connections\n", "");
        var attempts = new Queue<ExecuteResult>([new ExecuteResult(2, "", "no response\n"), new ExecuteResult(1, "", ""), success]);
        _fake.Execute = attempts.Dequeue;

        // Act
        var result = await _fake.Container.WaitForCommandAsync(Command, options: new ExecuteOptions { User = "postgres" }).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(success, result);
        Assert.Empty(attempts);
        Assert.All(_fake.Engine.Requests.Where(r => r.Path == "containers/c1/exec"), r =>
        {
            Assert.Contains("""["pg_isready","--host","localhost"]""", r.Body, StringComparison.Ordinal);
            Assert.Contains("\"User\":\"postgres\"", r.Body, StringComparison.Ordinal);
        });
        Assert.True(await _fake.IsWatchClosedAsync());
    }

    [Fact]
    public async Task WaitForCommandAsync_ContainerStops_TellsWhatTheLastAttemptPrinted()
    {
        // Arrange
        var attempts = 0;
        _fake.Execute = () => new ExecuteResult(2, "", ++attempts == 1 ? "starting\n" : "localhost:5432 - no response\n");

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert: not the arguments, which can be secrets.
        Assert.StartsWith(
            "Container 'db' stopped with exit code 3 before it could run 'pg_isready' successfully.", exception.Message, StringComparison.Ordinal);
        Assert.Contains(
            "\nLast attempt: 'pg_isready' in container 'db' ended with exit code 2.\nStandard output: empty\n"
            + "Standard error:\nlocalhost:5432 - no response\nState: ",
            exception.Message,
            StringComparison.Ordinal);
    }

    // Docker says why a command does not run in the same place, with an exit code from 126 to 128 and \r\n at the end.
    [Theory]
    [InlineData(2, "no response\r\n", "")]
    [InlineData(127, "no response\n", "")]
    [InlineData(127, "no response\r\n", "sh: nc: not found\n")]
    [InlineData(129, "no response\r\n", "")]
    public async Task WaitForCommandAsync_ProgramEndsAlmostLikeDocker_TellsWhatTheLastAttemptPrinted(int exitCode, string output, string error)
    {
        // Arrange
        var attempts = 0;
        _fake.Execute = () => ++attempts == 1 ? new ExecuteResult(2, "starting\n", "") : new ExecuteResult(exitCode, output, error);

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.Contains("no response", exception.Message, StringComparison.Ordinal);
    }

    // A container that is about to stop: the engine says so, or it cannot start the command, or the command is killed as well.
    [Theory]
    [InlineData(HttpStatusCode.Conflict, 0, "")]
    [InlineData(null, 127, NotAtTheMoment)]
    [InlineData(null, 128, "cannot exec in a stopped state\r\n")]
    [InlineData(null, 137, "")]
    public async Task WaitForCommandAsync_LaterAttemptsTellNothing_TellsWhatTheOneBeforePrinted(HttpStatusCode? refusal, int exitCode, string output)
    {
        // Arrange
        var attempts = 0;
        _fake.Execute = () =>
        {
            _fake.ExecRefusal = refusal;
            return ++attempts == 1 ? new ExecuteResult(2, "no response\n", "") : new ExecuteResult(exitCode, output, "");
        };

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.Contains("\nLast attempt: 'pg_isready' in container 'db' ended with exit code 2.", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(null)]
    public async Task WaitForCommandAsync_ContainerStopsBeforeTheCommandCanRun_TellsNothingAboutAnAttempt(HttpStatusCode? refusal)
    {
        // Arrange
        _fake.ExecRefusal = refusal;
        _fake.Execute = () => new ExecuteResult(128, "cannot exec in a stopped state\r\n", "");

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.DoesNotContain("Last attempt", exception.Message, StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
    }

    // Not together with the container, because that still runs. For example by the program timeout.
    [Fact]
    public async Task WaitForCommandAsync_LaterAttemptsAreKilledUntilTheTimeIsUp_TellsThat()
    {
        // Arrange
        var attempts = 0;
        _fake.Execute = () => ++attempts == 1 ? new ExecuteResult(2, "no response\n", "") : new ExecuteResult(137, "", "");

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => _fake.Container.WaitForCommandAsync(Command, TimeSpan.FromSeconds(3)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Contains("\nLast attempt: 'pg_isready' in container 'db' ended with exit code 137.", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("no response\n", "")]
    [InlineData("", "no response\n")]
    public async Task WaitForCommandAsync_KilledAttemptHasPrintedSomething_TellsThat(string output, string error)
    {
        // Arrange
        var attempts = 0;
        _fake.Execute = () => ++attempts == 1 ? new ExecuteResult(2, "starting\n", "") : new ExecuteResult(137, output, error);

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.Contains("no response", exception.Message, StringComparison.Ordinal);
    }

    // For example because the user or the directory of the options is not there.
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "Docker failed to run 'pg_isready' in container 'db': no command")]
    [InlineData(null, "OCI runtime exec failed: exec failed: unable to create new parent process: ")]
    public async Task WaitForCommandAsync_NoCommandCanRun_TellsWhy(HttpStatusCode? refusal, string reason)
    {
        // Arrange
        _fake.ExecRefusal = refusal;
        _fake.Execute = () => new ExecuteResult(127, NotAtTheMoment, "");

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.Contains(reason, exception.InnerException?.Message, StringComparison.Ordinal);
    }

    // The last one is a line for a shell as the name of the program. Docker escapes the quotes in it.
    [Theory]
    [InlineData(127, "exec: \"pg_isready\": executable file not found in $PATH")]
    [InlineData(126, "exec: \"pg_isready\": permission denied: unknown")]
    [InlineData(127, "exec: \"pg_isready --host \\\"localhost\\\"\": executable file not found in $PATH")]
    public async Task WaitForCommandAsync_DockerCannotStartTheProgram_ThrowsAtOnce(int exitCode, string reason)
    {
        // Arrange
        _fake.Execute = () => new ExecuteResult(
            exitCode, $"OCI runtime exec failed: exec failed: unable to start container process: {reason}\r\n", "");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _fake.Container.WaitForCommandAsync(Command).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
    }

    // The container is about to stop, or somebody pauses it at that moment.
    [Theory]
    [InlineData(127, NotAtTheMoment)]
    [InlineData(128, "OCI runtime exec failed: exec failed: cannot exec in a paused container (use --ignore-paused to override)\r\n")]
    public async Task WaitForCommandAsync_CommandCannotRunAtTheMoment_TriesAgain(int exitCode, string output)
    {
        // Arrange
        var attempts = new Queue<ExecuteResult>([new ExecuteResult(exitCode, output, ""), new ExecuteResult(0, "", "")]);
        _fake.Execute = attempts.Dequeue;

        // Act & Assert
        await _fake.Container.WaitForCommandAsync(Command).WaitAsync(Eventually.Limit);
    }

    [Fact]
    public async Task WaitForCommandAsync_ImpossibleArguments_ThrowsAndSendsNothing()
    {
        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>("command", () => _fake.Container.WaitForCommandAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>("command", () => _fake.Container.WaitForCommandAsync([]));
        await Assert.ThrowsAsync<ArgumentException>(() => _fake.Container.WaitForCommandAsync(Command, options: new ExecuteOptions { User = "" }));
        Assert.Empty(_fake.Engine.Requests);
    }

    private async Task<ContainerNotReadyException> FailAfterAttemptsAsync()
    {
        var waiting = _fake.Container.WaitForCommandAsync(Command);
        await Eventually.IsTrueAsync(
            "the second attempt has ended", () => _fake.Engine.Requests.Count(r => r.Path == "containers/c1/exec") >= 3);
        _fake.Exit(3);
        return await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));
    }
}
