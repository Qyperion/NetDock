using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;
using System.Text;

namespace NetDock.Tests.Files;

public sealed class ReadFileTests
{
    [Theory]
    [InlineData("ключ = 1\n")]
    [InlineData("")]
    public async Task ReadFileAsync_File_ReturnsItsContent(string content)
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/etc").AddFile("/etc/app.conf").AnswerWith(FakeFiles.File("app.conf", content));

        // Act
        var read = await files.Container.ReadFileAsync("/etc/app.conf");

        // Assert
        Assert.Equal(content, Encoding.UTF8.GetString(read));
        Assert.Equal(["HEAD /etc", "HEAD /etc/app.conf", "GET /etc/app.conf"], files.Requests);
    }

    [Theory]
    [InlineData("/etc", "'/etc' is a directory.", null)]
    [InlineData("/etc/missing", "'/etc/missing' does not exist.", HttpStatusCode.NotFound)]
    [InlineData("/etc/pipe", "'/etc/pipe' is neither a file nor a directory.", null)]
    [InlineData("/proc/cpuinfo", "'/proc' is kept in memory", null)]
    public async Task ReadFileAsync_NoFileThatTheEngineCanRead_Throws(string path, string reason, HttpStatusCode? status)
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/etc").Add("/etc/pipe", 1u << 25).AddDirectory("/proc");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.ReadFileAsync(path));

        // Assert
        Assert.StartsWith($"Docker failed to read '{path}' in container 'db': {reason}", exception.Message, StringComparison.Ordinal);
        Assert.Equal(status, exception.StatusCode);
    }

    [Fact]
    public async Task ReadFileAsync_FileWithoutItsEnd_NeverPassesForAWholeOne()
    {
        // Arrange
        var files = new FakeFiles().AddFile("/log");
        files.Download = new PieceStream(FakeFiles.ArchiveOf(FakeFiles.File("log", new string('x', 1500)))[..2000]);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.ReadFileAsync("/log"));

        // Assert
        Assert.StartsWith("Docker failed to read '/log' in container 'db': ", exception.Message, StringComparison.Ordinal);
    }

    // Another copy from the same container may still go on.
    [Fact]
    public async Task ReadFileAsync_AnswerBeginsAfterTheRequestTimeout_WaitsForIt()
    {
        // Arrange
        var files = new FakeFiles(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(500) })
            .AddFile("/log").AnswerWith(FakeFiles.File("log", "1"));
        files.DownloadDelay = TimeSpan.FromSeconds(1);

        // Act
        var read = await files.Container.ReadFileAsync("/log");

        // Assert
        Assert.Equal("1"u8, read);
    }

    [Fact]
    public async Task ReadFileAsync_CancelledBeforeTheAnswerBegins_EndsAtOnce()
    {
        // Arrange
        var files = new FakeFiles().AddFile("/log");
        files.DownloadDelay = TimeSpan.FromMinutes(10);
        using var cancellation = new CancellationTokenSource();

        // Act
        var reading = files.Container.ReadFileAsync("/log", cancellation.Token);
        await Eventually.IsTrueAsync("the file is asked for", () => files.Requests.Contains("GET /log"));
        await cancellation.CancelAsync();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Eventually.Limit));
    }

    // For example the source of a bind mount is gone. Then the engine finds nothing at all, not even the root directory.
    [Fact]
    public async Task ReadFileAsync_FileSystemThatTheEngineCannotOpen_DoesNotClaimThatTheFileIsMissing()
    {
        // Arrange
        var files = new FakeFiles { IsOutOfReach = true }.AddFile("/report");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.ReadFileAsync("/report"));

        // Assert
        Assert.Equal(
            "Docker failed to read '/report' in container 'db': the engine cannot open the file system of the container. The source of a bind "
            + "mount may be gone.",
            exception.Message);
        Assert.Null(exception.StatusCode);
    }

    [Fact]
    public async Task ReadFileAsync_Cancelled_EndsAtOnceAndClosesTheConnection()
    {
        // Arrange
        var files = new FakeFiles().AddFile("/log");
        files.Download = new PieceStream(FakeFiles.ArchiveOf(FakeFiles.File("log", new string('x', 1500)))[..2000]) { StaysOpen = true };
        using var cancellation = new CancellationTokenSource();

        // Act
        var reading = files.Container.ReadFileAsync("/log", cancellation.Token);
        await files.Download.Silence.WaitAsync(Eventually.Limit);
        await cancellation.CancelAsync();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Eventually.Limit));
        Assert.True(files.Download.IsDisposed);
    }

    [Fact]
    public async Task ReadFileAsync_NoSuchContainer_ThrowsWithTheReasonOfTheEngine()
    {
        // Arrange
        var handler = new FakeEngineHandler()
            .Answer(HttpMethod.Get, "containers/c1/json", HttpStatusCode.NotFound, """{"message":"No such container: c1"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => new DockerContainer(handler.CreateEngine(), "c1", "db").ReadFileAsync("/etc/app.conf"));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Docker failed to inspect container 'db': No such container: c1", exception.Message);
    }
}
