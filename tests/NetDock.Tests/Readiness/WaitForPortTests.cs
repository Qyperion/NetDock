using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Readiness;

public sealed class WaitForPortTests
{
    private readonly FakeContainer _fake = new();

    [Fact]
    public async Task WaitForPortAsync_ProcessListensLater_ReadsTheSocketsUntilItDoes()
    {
        // Arrange
        var attempts = new Queue<ExecuteResult>([Listen(), Listen("00000000:0050"), Listen("00000000:0050", "00000000:1F90")]);
        _fake.Execute = attempts.Dequeue;

        // Act
        await _fake.Container.WaitForPortAsync(8080).WaitAsync(Eventually.Limit);

        // Assert
        Assert.Empty(attempts);
        Assert.All(
            _fake.Engine.Requests.Where(r => r.Path == "containers/c1/exec"),
            r => Assert.Contains("""["cat","/proc/net/tcp","/proc/net/tcp6"]""", r.Body, StringComparison.Ordinal));
        Assert.True(await _fake.IsWatchClosedAsync());
    }

    [Theory]
    [InlineData("060011AC")] // 172.17.0.6
    [InlineData("00000000000000000000000000000000")] // ::
    [InlineData("341200FD000078560000000002000000")] // fd00:1234:5678::2
    [InlineData("0000000000000000FFFF0000060011AC")] // ::ffff:172.17.0.6
    public async Task WaitForPortAsync_AddressThatOthersReach_IsReady(string address)
    {
        // Arrange
        _fake.Execute = () => Listen("0100007F:1F90", $"{address}:1F90");

        // Act & Assert
        await _fake.Container.WaitForPortAsync(8080).WaitAsync(Eventually.Limit);
    }

    [Theory]
    [InlineData("0100007F", "127.0.0.1")]
    [InlineData("0A09087F", "127.8.9.10")]
    [InlineData("00000000000000000000000001000000", "::1")]
    [InlineData("0000000000000000FFFF00000100007F", "127.0.0.1")]
    public async Task WaitForPortAsync_OnlyALoopbackAddress_IsNotReadyAndSaysSo(string address, string expected)
    {
        // Arrange
        _fake.Execute = () => Listen("00000000:0050", $"{address}:1F90");

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.Contains(
            $"\nLast attempt: Port 8080 is open only on {expected}, which nobody outside the container can reach.\nState: ",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("80, 443", "00000000:01BB", "00000000:0050", "00000000000000000000000000000000:0050", "0100007F:1388")]
    public async Task WaitForPortAsync_NothingListensThere_TellsWhichPortsAreOpen(string expected, params string[] listeners)
    {
        // Arrange
        _fake.Execute = () => Listen(listeners);

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.Contains(
            $"\nLast attempt: Nothing listens on port 8080. Ports that can be reached from outside: {expected}.\nState: ",
            exception.Message,
            StringComparison.Ordinal);
    }

    // With a client, to another server, and one that is already closed.
    [Fact]
    public async Task WaitForPortAsync_OnlyConnectionsHaveThePort_IsNotReady()
    {
        // Arrange
        _fake.Execute = () => Print("060011AC:1F90 020011AC:9C4E 01", "060011AC:9C4E 020011AC:1F90 01", "060011AC:1F90 020011AC:9C50 06");

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.Contains("\nLast attempt: Nothing listens on port 8080.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForPortAsync_KernelWithoutIPv6_ReadsTheSocketsOfIPv4()
    {
        // Arrange: cat goes on after a file that is missing, and fails at the end.
        const string error = "cat: can't open '/proc/net/tcp6': No such file or directory\n";
        _fake.Execute = () => Listen("00000000:1F90") with { ExitCode = 1, Error = error };

        // Act & Assert
        await _fake.Container.WaitForPortAsync(8080).WaitAsync(Eventually.Limit);
    }

    // What engines answer when the container is about to stop, or when somebody pauses it at that moment.
    [Theory]
    [InlineData(126, "cannot exec in a stopped state: unknown\r\n")]
    [InlineData(127, "OCI runtime exec failed: exec failed: unable to create new parent process: namespace path: lstat /proc/42/ns/ipc: no such file or directory\r\n")]
    [InlineData(128, "OCI runtime exec failed: exec failed: cannot exec in a paused container (use --ignore-paused to override)\r\n")]
    [InlineData(137, "")]
    public async Task WaitForPortAsync_CommandCannotRunAtTheMoment_TriesAgain(int exitCode, string output)
    {
        // Arrange
        var attempts = new Queue<ExecuteResult>([new ExecuteResult(exitCode, output, ""), Listen("00000000:1F90")]);
        _fake.Execute = attempts.Dequeue;

        // Act & Assert
        await _fake.Container.WaitForPortAsync(8080).WaitAsync(Eventually.Limit);
    }

    // The engine refuses commands while the container is paused, between two runs or already stopped.
    [Fact]
    public async Task WaitForPortAsync_EngineRefusesTheCommand_WaitsUntilItDoesNot()
    {
        // Arrange
        _fake.ExecRefusal = HttpStatusCode.Conflict;
        _fake.Execute = () => Listen("00000000:1F90");

        // Act
        var waiting = _fake.Container.WaitForPortAsync(8080);
        await WaitForAttemptsAsync(2);
        var early = waiting.IsCompleted;
        _fake.ExecRefusal = null;
        await waiting.WaitAsync(Eventually.Limit);

        // Assert
        Assert.False(early);
    }

    [Fact]
    public async Task WaitForPortAsync_LastAttemptsCannotLook_TellsWhatTheOneBeforeSaw()
    {
        // Arrange: the second command fails, and the engine refuses all others.
        var attempts = new Queue<ExecuteResult>([Listen("00000000:0050"), new ExecuteResult(128, "cannot exec in a stopped state\r\n", "")]);
        _fake.Execute = () =>
        {
            _fake.ExecRefusal = attempts.Count == 1 ? HttpStatusCode.Conflict : null;
            return attempts.Dequeue();
        };

        // Act
        var exception = await FailAfterAttemptsAsync(4);

        // Assert
        Assert.Contains("\nLast attempt: Nothing listens on port 8080.", exception.Message, StringComparison.Ordinal);
    }

    // The container stops before the first look. The caller does not know the command, and the exit code says it all.
    [Theory]
    [InlineData(HttpStatusCode.Conflict, 0, "")]
    [InlineData(null, 127, "OCI runtime exec failed: exec failed: unable to create new parent process: namespace path: lstat /proc/42/ns/ipc: no such file or directory\r\n")]
    [InlineData(null, 128, "cannot exec in a stopped state\r\n")]
    [InlineData(null, 137, "")]
    public async Task WaitForPortAsync_ContainerStopsBeforeAnAttemptCanLook_TellsNothingAboutTheCommand(
        HttpStatusCode? refusal, int exitCode, string output)
    {
        // Arrange
        _fake.ExecRefusal = refusal;
        _fake.Execute = () => new ExecuteResult(exitCode, output, "");

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.StartsWith(
            "Container 'db' stopped with exit code 3 before it could listen on port 8080. The wait took ", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Last attempt", exception.Message, StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
    }

    // For example because somebody has paused the container.
    [Theory]
    [InlineData(HttpStatusCode.Conflict, "", "Docker failed to run 'cat' in container 'db': ")]
    [InlineData(null, "cannot exec in a paused container\r\n", "'cat' ended with exit code 128. cannot exec in a paused container\nState: ")]
    public async Task WaitForPortAsync_NoAttemptCanLookUntilTheTimeIsUp_TellsWhy(HttpStatusCode? refusal, string output, string expected)
    {
        // Arrange
        _fake.ExecRefusal = refusal;
        _fake.Execute = () => new ExecuteResult(128, output, "");

        // Act
        var exception = await Assert.ThrowsAsync<ContainerNotReadyException>(
            () => _fake.Container.WaitForPortAsync(8080, TimeSpan.FromSeconds(1)).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Contains($"\nLast attempt: {expected}", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForPortAsync_SocketsCannotBeRead_TellsWhy()
    {
        // Arrange
        _fake.Execute = () => new ExecuteResult(1, "", "cat: can't open '/proc/net/tcp': Permission denied\n");

        // Act
        var exception = await FailAfterAttemptsAsync();

        // Assert
        Assert.Contains(
            "\nLast attempt: 'cat' ended with exit code 1. cat: can't open '/proc/net/tcp': Permission denied\nState: ",
            exception.Message,
            StringComparison.Ordinal);
    }

    // Older engines give another exit code and add a word.
    [Theory]
    [InlineData(127, "")]
    [InlineData(126, ": unknown")]
    public async Task WaitForPortAsync_ContainerHasNoCat_ThrowsAtOnceAndNamesOtherWaits(int exitCode, string end)
    {
        // Arrange
        const string reason = "OCI runtime exec failed: exec failed: unable to start container process: exec: \"cat\": executable file not found in $PATH";
        _fake.Execute = () => new ExecuteResult(exitCode, $"{reason}{end}\r\n", "");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _fake.Container.WaitForPortAsync(8080).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(
            "Container 'db' has no program 'cat', which is needed to see its ports. "
            + "Wait with WaitForLogAsync, WaitForHttpAsync, WaitForHealthyAsync or WaitUntilAsync instead.",
            exception.Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(65536)]
    public async Task WaitForPortAsync_ImpossiblePort_ThrowsAndSendsNothing(int port)
    {
        // Act
        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>("containerPort", () => _fake.Container.WaitForPortAsync(port));

        // Assert
        Assert.StartsWith("Ports go from 1 to 65535.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_fake.Engine.Requests);
    }

    // The digits are those of the kernel, for example 00000000:0050 for port 80 on all addresses of IPv4.
    private static ExecuteResult Listen(params string[] addresses) => Print([.. addresses.Select(a => $"{a} 00000000:0000 0A")]);

    // What cat prints for sockets with these local addresses, remote addresses and states.
    private static ExecuteResult Print(params string[] sockets)
    {
        const string header = "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode\n";
        const string rest = "00000000:00000000 00:00000000 00000000     0        0 336895 1 00000000b4a4b05e 100 0 0 10 0\n";
        return new ExecuteResult(0, header + string.Concat(sockets.Select((s, i) => $"   {i}: {s} {rest}")), "");
    }

    private Task WaitForAttemptsAsync(int count) => Eventually.IsTrueAsync(
        $"attempt {count} has begun", () => _fake.Engine.Requests.Count(r => r.Path == "containers/c1/exec") >= count);

    // Lets all attempts but the last one fail before the container stops, however long that takes.
    private async Task<ContainerNotReadyException> FailAfterAttemptsAsync(int count = 2)
    {
        var waiting = _fake.Container.WaitForPortAsync(8080);
        await WaitForAttemptsAsync(count);
        _fake.Exit(3);
        return await Assert.ThrowsAsync<ContainerNotReadyException>(() => waiting.WaitAsync(Eventually.Limit));
    }
}
