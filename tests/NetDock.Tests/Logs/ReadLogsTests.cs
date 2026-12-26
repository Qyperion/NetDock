using NetDock.Cli;
using NetDock.Containers;
using NetDock.Engine;
using NetDock.Logs;
using NetDock.Tests.Fakes;

using System.IO.Pipelines;
using System.Net;
using System.Text;

namespace NetDock.Tests.Logs;

public sealed class ReadLogsTests
{
    private const string Multiplexed = "application/vnd.docker.multiplexed-stream";
    private const string Raw = "application/vnd.docker.raw-stream";

    private readonly FakeEngineHandler _handler = new();
    private readonly DockerContainer _container;

    public ReadLogsTests() => _container = new DockerContainer(_handler.CreateEngine(), "c1", "db");

    public static TheoryData<LogOptions?, string> Queries => new()
    {
        { null, "" },
        { new LogOptions { Follow = true }, "&follow=true" },
        { new LogOptions { Tail = 0 }, "&tail=0" },
        { new LogOptions { Since = DateTimeOffset.Parse("2026-05-01T10:00:02.0123456Z") }, "&since=1777629602.012345600" },
        { new LogOptions { Since = DateTimeOffset.Parse("2026-05-01T13:00:02+03:00") }, "&since=1777629602.000000000" },
        { new LogOptions { Since = DateTimeOffset.Parse("1969-12-31T23:59:58.5Z") }, "&since=-2.500000000" },
        { new LogOptions { Follow = true, Since = DateTimeOffset.UnixEpoch, Tail = 50 }, "&follow=true&since=0.000000000&tail=50" },
    };

    [Theory]
    [MemberData(nameof(Queries))]
    public async Task ReadLogsAsync_Options_AreInTheQuery(LogOptions? options, string expected)
    {
        // Arrange
        Answer(Multiplexed, new PieceStream());

        // Act
        await ReadAsync(options);

        // Assert
        Assert.Equal($"GET containers/c1/logs?stdout=true&stderr=true{expected}", Assert.Single(_handler.Requests).ToString());
    }

    [Fact]
    public void ReadLogsAsync_NegativeTail_ThrowsAtTheCall()
    {
        // Act
        var exception = Assert.Throws<ArgumentException>("options", () => _container.ReadLogsAsync(new LogOptions { Tail = -5 }));

        // Assert: some cultures write another minus.
        Assert.StartsWith($"LogOptions.Tail has to be zero or more, and not {-5}.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadLogsAsync_NotEnumerated_SendsNothingAndEveryEnumerationReadsAgain()
    {
        // Arrange
        Answer(Multiplexed, new PieceStream(Frame.Output("first\n")));
        Answer(Multiplexed, new PieceStream(Frame.Output("second\n")));

        // Act
        var log = _container.ReadLogsAsync();
        var before = _handler.Requests.Count;
        var first = await log.ToListAsync();
        var second = await log.ToListAsync();

        // Assert
        Assert.Equal(0, before);
        Assert.Equal([new LogLine(LogSource.Output, "first")], first);
        Assert.Equal([new LogLine(LogSource.Output, "second")], second);
    }

    [Theory]
    [InlineData(Multiplexed, true)]
    [InlineData(Raw, false)]
    public async Task ReadLogsAsync_ContentType_TellsWhetherThereAreFrames(string contentType, bool hasFrames)
    {
        // Arrange
        Answer(contentType, new PieceStream(hasFrames ? Frame.Error("no license\n") : Encoding.UTF8.GetBytes("no license\r\n")));

        // Act
        var lines = await ReadAsync();

        // Assert
        Assert.Equal([new LogLine(hasFrames ? LogSource.Error : LogSource.Output, "no license")], lines);
    }

    [Fact]
    public async Task ReadLogsAsync_LongerThanTheRequestTimeout_ReadsToTheEnd()
    {
        // Arrange
        var body = new Pipe();
        Answer(Multiplexed, body.Reader.AsStream());
        var engine = _handler.CreateEngine(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(500) });

        // Act
        var reading = new DockerContainer(engine, "c1", "db").ReadLogsAsync(new LogOptions { Follow = true }).ToListAsync().AsTask();
        await Task.Delay(TimeSpan.FromSeconds(1));
        await body.Writer.WriteAsync(Frame.Output("late\n"));
        await body.Writer.CompleteAsync();

        // Assert
        Assert.Equal([new LogLine(LogSource.Output, "late")], await reading.WaitAsync(Eventually.Limit));
    }

    [Fact]
    public async Task ReadLogsAsync_CallerStopsEarly_ClosesTheConnection()
    {
        // Arrange
        var body = new PieceStream(Frame.Output("first\n"), Frame.Output("second\n")) { StaysOpen = true };
        Answer(Multiplexed, body);

        // Act
        await foreach (var _ in _container.ReadLogsAsync(new LogOptions { Follow = true }))
            break;

        // Assert
        Assert.True(body.IsDisposed);
    }

    [Fact]
    public async Task ReadLogsAsync_CancelledWhileTheLogIsSilent_EndsAtOnceAndClosesTheConnection()
    {
        // Arrange
        var body = new PieceStream(Frame.Output("first\n")) { StaysOpen = true };
        Answer(Multiplexed, body);
        using var cancellation = new CancellationTokenSource();
        var lines = new List<LogLine>();

        // Act
        var reading = ReadIntoAsync(lines, cancellation.Token);
        await body.Silence.WaitAsync(Eventually.Limit);
        await cancellation.CancelAsync();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Eventually.Limit));
        Assert.Single(lines);
        Assert.True(body.IsDisposed);
    }

    [Fact]
    public async Task ReadLogsAsync_CancelledWhileLinesAreWaiting_ReturnsNoneOfThem()
    {
        // Arrange
        Answer(Multiplexed, new PieceStream(Frame.Output("first\nsecond\nthird\n")));
        using var cancellation = new CancellationTokenSource();
        var lines = new List<LogLine>();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var line in _container.ReadLogsAsync().WithCancellation(cancellation.Token))
            {
                lines.Add(line);
                await cancellation.CancelAsync();
            }
        });

        // Assert
        Assert.Equal([new LogLine(LogSource.Output, "first")], lines);
    }

    [Theory]
    [InlineData(Multiplexed)]
    [InlineData(Raw)]
    public async Task ReadLogsAsync_ConnectionBreaks_ReturnsWhatCameAndThrows(string contentType)
    {
        // Arrange
        var cause = new IOException("The pipe is broken.");
        var line = contentType == Raw ? "first\n"u8.ToArray() : Frame.Output("first\n");
        Answer(contentType, new PieceStream(line) { Failure = cause });
        var lines = new List<LogLine>();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ReadIntoAsync(lines));

        // Assert
        Assert.Equal("Docker failed to read the log of container 'db': The pipe is broken.", exception.Message);
        Assert.Same(cause, exception.InnerException);
        Assert.Equal([new LogLine(LogSource.Output, "first")], lines);
    }

    [Fact]
    public async Task ReadLogsAsync_ConnectionClosesBetweenTwoLines_DoesNotLookLikeTheEnd()
    {
        // Arrange
        var answer = $"HTTP/1.1 200 OK\r\nContent-Type: {Raw}\r\nTransfer-Encoding: chunked\r\n\r\n6\r\nfirst\n\r\n";
        var handler = new SocketsHttpHandler { ConnectCallback = (_, _) => new(new PieceStream(Encoding.ASCII.GetBytes(answer))) };
        var options = new DockerEngineOptions();
        var endpoint = new EngineEndpoint(new Uri("unix:///run/docker.sock"), "a test");
        await using var engine = new DockerEngine(new EngineClient(handler, options, endpoint), new DockerCli(options, endpoint), options, endpoint);
        var lines = new List<LogLine>();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(async () =>
        {
            await foreach (var line in new DockerContainer(engine, "c1", "db").ReadLogsAsync())
                lines.Add(line);
        });

        // Assert
        Assert.StartsWith("Docker failed to read the log of container 'db': The response ended prematurely", exception.Message, StringComparison.Ordinal);
        Assert.Equal([new LogLine(LogSource.Output, "first")], lines);
    }

    [Fact]
    public async Task ReadLogsAsync_EngineRefuses_Throws()
    {
        // Arrange
        _handler.Answer(HttpMethod.Get, "containers/c1/logs", HttpStatusCode.NotFound, """{"message":"No such container: c1"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ReadAsync());

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Docker failed to read the log of container 'db': No such container: c1", exception.Message);
    }

    private void Answer(string contentType, Stream body) =>
        _handler.Answer(HttpMethod.Get, "containers/c1/logs", (_, _) => Task.FromResult(FakeEngineHandler.CreateResponse(body, contentType)));

    private async Task<List<LogLine>> ReadAsync(LogOptions? options = null) => await _container.ReadLogsAsync(options).ToListAsync();

    private async Task ReadIntoAsync(List<LogLine> lines, CancellationToken cancellationToken = default)
    {
        await foreach (var line in _container.ReadLogsAsync(cancellationToken: cancellationToken))
            lines.Add(line);
    }
}
