using NetDock.Cli;
using NetDock.Tests.Fakes;

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;

namespace NetDock.Tests.Cli;

public sealed class DockerCliTests : IDisposable
{
    private static readonly IDictionary<string, string> NoSecrets = ReadOnlyDictionary<string, string>.Empty;

    private readonly FakeDocker _docker = new();
    private readonly ConcurrentQueue<string> _log = [];

    public void Dispose() => _docker.Dispose();

    [Fact]
    public async Task RunAsync_Arguments_ReachTheCommandUnchanged()
    {
        // Arrange
        string[] arguments =
        [
            "plain", "two words", "a \"quoted\" word", "\"", @"C:\two words\", @"\\server\share\", @"\", "", "--option", "-", "$HOME %PATH% ^& | > *",
            "it's", "два слова", "two\nlines", _docker.DirectoryPath,
        ];

        // Act
        await _docker.CreateCli().RunAsync("do it", arguments, NoSecrets, CancellationToken.None);

        // Assert
        Assert.Equal(arguments, Assert.Single(_docker.Calls).Arguments);
    }

    [Fact]
    public async Task RunAsync_Secrets_AreInTheEnvironmentOfTheCommandOnly()
    {
        // Arrange
        const string value = "a \"b\" \\ $HOME\nдва";
        var secrets = new Dictionary<string, string> { ["FEED_TOKEN"] = value, ["EMPTY"] = "" };

        // Act
        await _docker.CreateCli().RunAsync("do it", [_docker.DirectoryPath], secrets, CancellationToken.None);

        // Assert
        var call = Assert.Single(_docker.Calls);
        Assert.Equal(new Dictionary<string, string?> { ["FEED_TOKEN"] = value, ["EMPTY"] = "" }, call.ChangedVariables);
        Assert.Equal([_docker.DirectoryPath], call.Arguments);
        Assert.Null(Environment.GetEnvironmentVariable("FEED_TOKEN"));
    }

    [Fact]
    public async Task RunAsync_FailedCommand_ThrowsWithTheLast100LinesOfItsOutput()
    {
        // Arrange
        _docker.With("error.txt", string.Concat(Enumerable.Range(1, 150).Select(i => $"рядок {i}\n"))).With("exit-code.txt", "3");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _docker.CreateCli().RunAsync("pull image 'redis'", [_docker.DirectoryPath], NoSecrets, CancellationToken.None));

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.Equal(
            ["Docker failed to pull image 'redis': exit code 3.", .. Enumerable.Range(51, 100).Select(i => $"рядок {i}")],
            exception.Message.Split('\n'));
    }

    [Fact]
    public async Task RunAsync_MuchOnBothOutputs_ReadsThemAtTheSameTime()
    {
        // Arrange
        var much = string.Concat(Enumerable.Repeat(new string('.', 100) + '\n', 20_000));
        _docker.With("error.txt", much).With("output.txt", much + "the end").With("exit-code.txt", "1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _docker.CreateCli().RunAsync("do it", [_docker.DirectoryPath], NoSecrets, CancellationToken.None).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Contains("the end", exception.Message.Split('\n'));
    }

    [Fact]
    public async Task RunAsync_LinesOnBothOutputs_AreBothInTheException()
    {
        // Arrange
        _docker.With("error.txt", "from the errors").With("output.txt", "from the output").With("exit-code.txt", "1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => _docker.CreateCli().RunAsync("do it", [_docker.DirectoryPath], NoSecrets, CancellationToken.None));

        // Assert
        Assert.Equal(["Docker failed to do it: exit code 1.", "from the errors", "from the output"], exception.Message.Split('\n').Order());
    }

    [Fact]
    public async Task RunAsync_SecretInTheOutputAndInAnArgument_IsNeitherInTheExceptionNorInTheLog()
    {
        // Arrange
        var secrets = new Dictionary<string, string> { ["TOKEN"] = "t0ken" };
        string[] arguments = ["--build-arg", "URL=https://me:t0ken@feed", _docker.DirectoryPath];
        _docker.With("error.txt", "#5 RUN curl https://me:t0ken@feed\n").With("exit-code.txt", "1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => CreateLoggingCli().RunAsync("build image 't0ken'", arguments, secrets, CancellationToken.None));

        // Assert
        Assert.Equal("Docker failed to build image '***': exit code 1.\n#5 RUN curl https://me:***@feed", exception.Message);
        Assert.Contains("--build-arg URL=https://me:***@feed", Assert.Single(_log), StringComparison.Ordinal);
        Assert.Equal(arguments, Assert.Single(_docker.Calls).Arguments);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("7")]
    public async Task RunAsync_EndedCommand_LogsOneLineWithItsExitCodeAndDuration(string exitCode)
    {
        // Arrange
        _docker.With("exit-code.txt", exitCode).With("output.txt", "not in the log");

        // Act
        await Record.ExceptionAsync(() => CreateLoggingCli().RunAsync(
            "do it", ["pull", "", "a \"b\"", "two\r\nlines", _docker.DirectoryPath], NoSecrets, CancellationToken.None));

        // Assert
        var expected = $"docker pull \"\" \"a \\\"b\\\"\" \"two\\nlines\" \"{_docker.DirectoryPath}\" ended with exit code {exitCode} (";
        Assert.Matches($@"^{Regex.Escape(expected)}\d+ ms\)\z", Assert.Single(_log));
    }

    [Fact]
    public async Task RunAsync_OutputOfACommandThatSucceeds_ReachesTheCallerLineByLine()
    {
        // Arrange: more lines than an exception would have.
        string[] errors = [.. Enumerable.Range(1, 150).Select(i => $"рядок {i}")];
        _docker.With("error.txt", string.Join('\n', errors)).With("output.txt", "the output\n");
        var lines = new ConcurrentQueue<string>();

        // Act
        await _docker.CreateCli().RunAsync("do it", [_docker.DirectoryPath], NoSecrets, CancellationToken.None, lines.Enqueue);

        // Assert
        Assert.Equal(errors, lines.Where(l => l != "the output"));
        Assert.Single(lines, "the output");
    }

    [Fact]
    public async Task RunAsync_Cancelled_KillsTheCommandWithItsChildren()
    {
        // Arrange
        _docker.With("hang");
        using var cancellation = new CancellationTokenSource();
        var command = CreateLoggingCli().RunAsync("do it", ["build", _docker.DirectoryPath], NoSecrets, cancellation.Token);
        await _docker.WaitForItsProcessesAsync();

        // Act
        cancellation.Cancel();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        await Eventually.IsTrueAsync("both processes have ended", () => IsReleased("parent.lock") && IsReleased("child.lock"));
        Assert.Matches(@"^docker build .+ was cancelled \(\d+ ms\)\z", Assert.Single(_log));
    }

    [Fact]
    public async Task RunAsync_CancelledWhileAnotherProcessHoldsTheOutput_ThrowsAllTheSame()
    {
        // Arrange: the program soon ends by itself, and within the five seconds that follow the cancellation has to come.
        _docker.With("orphan");
        var cli = _docker.CreateCli(outputTimeout: TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var command = cli.RunAsync("do it", [_docker.DirectoryPath], NoSecrets, cancellation.Token);
        await _docker.WaitForItsProcessesAsync();

        // Act
        cancellation.Cancel();
        var exception = await Record.ExceptionAsync(() => command.WaitAsync(Eventually.Limit));
        var stillRuns = !IsReleased("child.lock");
        File.Delete(InDirectory("orphan"));
        await Eventually.IsTrueAsync("the child has ended", () => IsReleased("child.lock"));

        // Assert
        Assert.True(stillRuns);
        Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(exception).CancellationToken);
    }

    [Fact]
    public async Task RunAsync_CommandEndsWhileAnotherProcessHoldsTheOutput_ThrowsWhatItWrote()
    {
        // Arrange
        _docker.With("orphan").With("error.txt", "no such host\n").With("exit-code.txt", "1");
        var cli = _docker.CreateCli(outputTimeout: TimeSpan.FromSeconds(2));

        // Act
        var exception = await Record.ExceptionAsync(
            () => cli.RunAsync("do it", [_docker.DirectoryPath], NoSecrets, CancellationToken.None).WaitAsync(Eventually.Limit));
        var stillRuns = !IsReleased("child.lock");
        File.Delete(InDirectory("orphan"));
        await Eventually.IsTrueAsync("the child has ended", () => IsReleased("child.lock"));

        // Assert
        Assert.True(stillRuns);
        Assert.Equal("Docker failed to do it: exit code 1.\nno such host", Assert.IsType<DockerException>(exception).Message);
    }

    [Fact]
    public async Task DisposeAsync_CommandRuns_KillsItWithItsChildren()
    {
        // Arrange
        _docker.With("hang");
        var cli = CreateLoggingCli();
        var command = cli.RunAsync("pull image 'redis'", ["pull", _docker.DirectoryPath], NoSecrets, CancellationToken.None);
        await _docker.WaitForItsProcessesAsync();

        // Act
        await cli.DisposeAsync();

        // Assert
        Assert.True(IsReleased("parent.lock"));
        var exception = await Assert.ThrowsAsync<DockerException>(() => command.WaitAsync(Eventually.Limit));
        Assert.Equal("Docker failed to pull image 'redis': the connection was disposed.", exception.Message);
        await Eventually.IsTrueAsync("its child has ended, too", () => IsReleased("child.lock"));
        Assert.Matches(@"^docker pull .+ was cancelled \(\d+ ms\)\z", Assert.Single(_log));
    }

    [Fact]
    public async Task DisposeAsync_CommandWasCancelledJustNow_WaitsForItsEndToo()
    {
        // Arrange
        _docker.With("hang");
        var cli = _docker.CreateCli();
        using var cancellation = new CancellationTokenSource();
        var command = cli.RunAsync("do it", [_docker.DirectoryPath], NoSecrets, cancellation.Token);
        await _docker.WaitForItsProcessesAsync();

        // Act
        cancellation.Cancel();
        await cli.DisposeAsync();

        // Assert
        Assert.True(IsReleased("parent.lock"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.WaitAsync(Eventually.Limit));
        await Eventually.IsTrueAsync("its child has ended, too", () => IsReleased("child.lock"));
    }

    [Fact]
    public async Task DisposeAsync_CommandIsJustStarting_WaitsForItsEnd()
    {
        // Arrange
        _docker.With("hang");
        var cli = _docker.CreateCli();
        var disposing = Task.CompletedTask;
        var returnedAtOnce = false;
        var secrets = new SecretsForTheStart(() =>
        {
            disposing = cli.DisposeAsync().AsTask();
            returnedAtOnce = SpinWait.SpinUntil(() => disposing.IsCompleted, TimeSpan.FromMilliseconds(100));
        });

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => cli.RunAsync("pull image 'redis'", [_docker.DirectoryPath], secrets, CancellationToken.None).WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal("Docker failed to pull image 'redis': the connection was disposed.", exception.Message);
        Assert.False(returnedAtOnce);
        await disposing.WaitAsync(Eventually.Limit);
    }

    [Fact]
    public async Task DisposeAsync_TwiceAtTheSameTime_BothWaitForTheCommand()
    {
        // Arrange
        _docker.With("hang");
        var cli = _docker.CreateCli();
        var command = cli.RunAsync("do it", [_docker.DirectoryPath], NoSecrets, CancellationToken.None);
        await _docker.WaitForItsProcessesAsync();

        // Act
        var first = cli.DisposeAsync().AsTask();
        await cli.DisposeAsync();

        // Assert
        Assert.True(IsReleased("parent.lock"));
        await first.WaitAsync(Eventually.Limit);
        await Assert.ThrowsAsync<DockerException>(() => command.WaitAsync(Eventually.Limit));
        await Eventually.IsTrueAsync("its child has ended, too", () => IsReleased("child.lock"));
    }

    // A cancellation comes to the last command first and stops the next one only when that returns.
    [Fact(Skip = "Elsewhere nobody finds a child whose parent has ended.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task DisposeAsync_LogOfAnEndedCommandWaitsForADisposal_StopsTheOtherCommandAllTheSame()
    {
        // Arrange
        _docker.With("hang");
        using var other = new FakeDocker().With("leave");
        var disposals = new ConcurrentQueue<bool>();
        DockerCli? cli = null;
        cli = _docker.CreateCli(new DockerEngineOptions
        {
            Log = _ => disposals.Enqueue(cli!.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5))),
        });
        var hanging = cli.RunAsync("do it", [_docker.DirectoryPath], NoSecrets, CancellationToken.None);
        await _docker.WaitForItsProcessesAsync();
        var ended = cli.RunAsync("do it", [other.DirectoryPath], NoSecrets, CancellationToken.None);
        await other.WaitForItsProcessesAsync();
        // Nothing tells when the library has noticed the end of the program and waits for that of its output.
        await Task.Delay(500);

        // Act
        await cli.DisposeAsync();

        // Assert
        await Assert.ThrowsAsync<DockerException>(() => hanging.WaitAsync(Eventually.Limit));
        await Assert.ThrowsAsync<DockerException>(() => ended.WaitAsync(Eventually.Limit));
        Assert.Equal([true, true], disposals);
        await Eventually.IsTrueAsync(
            "both children have ended", () => IsReleased("child.lock") && IsReleased(Path.Combine(other.DirectoryPath, "child.lock")));
    }

    [Fact]
    public async Task RunAsync_DisposedBefore_ThrowsAndStartsNothing()
    {
        // Arrange
        var cli = CreateLoggingCli();
        await cli.DisposeAsync();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => cli.RunAsync("pull image 'redis'", [_docker.DirectoryPath], NoSecrets, CancellationToken.None));

        // Assert
        Assert.Equal("Docker failed to pull image 'redis': the connection was disposed.", exception.Message);
        Assert.Empty(_docker.Calls);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task RunAsync_CommandLongerThanTheRequestTimeout_IsWaitedFor()
    {
        // Arrange: no process is that fast.
        var options = new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(1) };

        // Act
        await _docker.CreateCli(options).RunAsync("do it", [_docker.DirectoryPath], NoSecrets, CancellationToken.None);

        // Assert
        Assert.Single(_docker.Calls);
    }

    [Fact]
    public async Task RunAsync_CancelledBefore_StartsNothing()
    {
        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateLoggingCli().RunAsync("do it", [_docker.DirectoryPath], NoSecrets, new CancellationToken(canceled: true)));

        // Assert
        Assert.Empty(_docker.Calls);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task RunAsync_ProgramThatCannotStart_ThrowsWithTheReason()
    {
        // Arrange
        _docker.With("docker", "not a program");
        var cli = new DockerCli(new DockerEngineOptions(), FakeDocker.Endpoint, InDirectory("docker"));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => cli.RunAsync("pull image 'redis'", ["pull"], NoSecrets, CancellationToken.None));

        // Assert
        var reason = Assert.IsType<Win32Exception>(exception.InnerException).Message;
        Assert.Contains(InDirectory("docker"), reason, StringComparison.Ordinal);
        Assert.Equal($"Docker failed to pull image 'redis': {reason}", exception.Message);
    }

    [Fact]
    public async Task ReadAsync_EndOfAnOutput_ClosesIt()
    {
        // Arrange
        var output = new MemoryStream("first\nlast"u8.ToArray());
        var lines = new Queue<string>();

        // Act
        await DockerCli.ReadAsync(new StreamReader(output), lines);

        // Assert
        Assert.Equal(["first", "last"], lines);
        Assert.False(output.CanRead);
    }

    [Fact]
    public void OutputTimeout_NotSet_IsTenSeconds() => Assert.Equal(TimeSpan.FromSeconds(10), _docker.CreateCli().OutputTimeout);

    private DockerCli CreateLoggingCli() => _docker.CreateCli(new DockerEngineOptions { Log = _log.Enqueue });

    private string InDirectory(string name) => Path.Combine(_docker.DirectoryPath, name);

    // The system releases the lock file of a process when the process ends.
    private bool IsReleased(string lockFile)
    {
        try
        {
            using var _ = File.Open(InDirectory(lockFile), FileMode.Open, FileAccess.Write, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // The library reads the pairs right before it starts the program.
    private sealed class SecretsForTheStart(Action whenRead) : Dictionary<string, string>, IEnumerable<KeyValuePair<string, string>>
    {
        IEnumerator<KeyValuePair<string, string>> IEnumerable<KeyValuePair<string, string>>.GetEnumerator()
        {
            whenRead();
            return GetEnumerator();
        }
    }
}
