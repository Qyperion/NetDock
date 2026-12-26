using NetDock.Files;
using NetDock.Tests.Fakes;

using System.Formats.Tar;

namespace NetDock.Tests.Files;

public sealed class CopyToTests : IDisposable
{
    private const UnixFileMode ReadableByTheGroup = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
    private const UnixFileMode OnlyForTheOwner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode RunnableByAll =
        OnlyForTheOwner | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly HostDirectory _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task CopyToAsync_File_BelongsToTheRootUserAndKeepsItsTimeAndItsPermissions()
    {
        // Arrange
        var source = _host.Write("app.conf", "ключ = 1\n");
        File.SetLastWriteTimeUtc(source, new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(source, ReadableByTheGroup);

        var files = new FakeFiles().AddDirectory("/etc").AcceptUploads();

        // Act
        await files.Container.CopyToAsync(source, "/etc/renamed.conf");

        // Assert
        Assert.Equal(["HEAD /etc", "HEAD /etc/renamed.conf", "PUT /etc/&noOverwriteDirNonDir=true"], files.Requests);
        var entry = Assert.Single(files.ReadUpload());
        Assert.Equal((TarEntryType.RegularFile, "renamed.conf", 0, 0), (entry.EntryType, entry.Name, entry.Uid, entry.Gid));
        Assert.Equal(OperatingSystem.IsWindows() ? RunnableByAll : ReadableByTheGroup, entry.Mode);
        Assert.Equal(DateTimeOffset.Parse("2026-05-01T10:00:00Z"), entry.ModificationTime);
        Assert.Equal("ключ = 1\n", FakeFiles.TextOf(entry));
    }

    [Fact]
    public async Task CopyToAsync_NewDirectory_IsSentWithAllItsDirectories()
    {
        // Arrange
        _host.Write("tree/file", "1");
        _host.Write("tree/sub/deeper/inner", "2");
        Directory.CreateDirectory(_host.At("tree/empty"));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_host.At("tree/sub"), OnlyForTheOwner);

        var files = new FakeFiles().AddDirectory("/srv").AcceptUploads();

        // Act: a separator at the end changes nothing.
        await files.Container.CopyToAsync(_host.At("tree") + Path.DirectorySeparatorChar, "/srv/a/b/");

        // Assert
        Assert.Equal(["HEAD /srv", "HEAD /srv/a", "PUT /srv/&noOverwriteDirNonDir=true"], files.Requests);
        var entries = files.ReadUpload().ToDictionary(e => e.Name.TrimEnd('/'));
        Assert.Equal(
            ["a/b", "a/b/empty", "a/b/file", "a/b/sub", "a/b/sub/deeper", "a/b/sub/deeper/inner"],
            entries.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("1", FakeFiles.TextOf(entries["a/b/file"]));
        Assert.Equal("2", FakeFiles.TextOf(entries["a/b/sub/deeper/inner"]));
        Assert.Equal(TarEntryType.Directory, entries["a/b/empty"].EntryType);
        Assert.Equal(OperatingSystem.IsWindows() ? RunnableByAll : OnlyForTheOwner, entries["a/b/sub"].Mode);
    }

    // An entry for a directory that exists would take it away from its owner, for example the data directory of a database.
    [Fact]
    public async Task CopyToAsync_DirectoryThatExists_GetsNoEntryForWhatIsThere()
    {
        // Arrange
        _host.Write("tree/data/file", "1");
        _host.Write("tree/data/new/file", "2");
        Directory.CreateDirectory(_host.At("tree/logs"));
        var files = new FakeFiles()
            .AddDirectory("/srv").AddDirectory("/srv/data").AddDirectory("/srv/logs").AddFile("/srv/data/file")
            .AcceptUploads();

        // Act
        await files.Container.CopyToAsync(_host.At("tree"), "/srv");

        // Assert
        Assert.Equal("PUT /srv/&noOverwriteDirNonDir=true", files.Requests.Last());
        Assert.Equal(["data/file", "data/new", "data/new/file"], files.ReadUpload().Select(e => e.Name.TrimEnd('/')).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("HEAD /srv/data/new/file", files.Requests);
    }

    [Fact]
    public async Task CopyToAsync_Links_AreCopiedAsWhatTheyLeadTo()
    {
        // Arrange
        _host.Write("elsewhere/file", "linked");
        Directory.CreateDirectory(_host.At("tree"));
        File.CreateSymbolicLink(_host.At("tree/file"), _host.At("elsewhere/file"));
        Directory.CreateSymbolicLink(_host.At("tree/directory"), _host.At("elsewhere"));
        // Twice the same directory, but not one in the other.
        Directory.CreateSymbolicLink(_host.At("tree/again"), _host.At("elsewhere"));
        Directory.CreateSymbolicLink(_host.At("link to the tree"), _host.At("tree"));
        var files = new FakeFiles().AcceptUploads();

        // Act
        await files.Container.CopyToAsync(_host.At("link to the tree"), "/srv");

        // Assert
        var entries = files.ReadUpload();
        Assert.Equal(
            ["srv", "srv/again", "srv/again/file", "srv/directory", "srv/directory/file", "srv/file"],
            entries.Select(e => e.Name.TrimEnd('/')).Order(StringComparer.Ordinal));
        Assert.All(entries.Where(e => e.Name.EndsWith("/file", StringComparison.Ordinal)), e => Assert.Equal("linked", FakeFiles.TextOf(e)));
        Assert.DoesNotContain(entries, e => e.EntryType == TarEntryType.SymbolicLink);
    }

    [Fact]
    public async Task CopyToAsync_DirectoryThatContainsItself_ThrowsWithTheLinkAndSendsNothing()
    {
        // Arrange
        _host.Write("tree/sub/file", "1");
        Directory.CreateSymbolicLink(_host.At("tree/sub/loop"), _host.At("tree"));
        var files = new FakeFiles();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyToAsync(_host.At("tree"), "/srv"));

        // Assert
        Assert.Equal(
            $"Docker failed to copy '{_host.At("tree")}' to '/srv' in container 'db': "
            + $"The link '{_host.At("tree/sub/loop")}' leads to '{_host.At("tree")}', which contains the link.",
            exception.Message);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("missing/file")]
    public async Task CopyToAsync_NothingAtTheHostPath_ThrowsAndSendsNothing(string path)
    {
        // Arrange
        var files = new FakeFiles();

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("hostPath", () => files.Container.CopyToAsync(_host.At(path), "/srv"));

        // Assert
        Assert.StartsWith($"'{_host.At(path)}' does not exist.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(files.Engine.Requests);
    }

    [Theory]
    [InlineData("file", "/srv/directory", "'/srv/directory' is a directory, and the path has to name the file itself.")]
    [InlineData("tree", "/srv/file", "'/srv/file' is not a directory.")]
    [InlineData("tree", "/srv/directory", "'/srv/directory/sub' is not a directory.")]
    public async Task CopyToAsync_SomethingElseInItsPlace_ThrowsAndSendsNothing(string source, string target, string reason)
    {
        // Arrange
        _host.Write("file", "1");
        _host.Write("tree/sub/file", "2");
        var files = new FakeFiles()
            .AddDirectory("/srv").AddFile("/srv/file")
            .AddDirectory("/srv/directory").AddFile("/srv/directory/sub");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyToAsync(_host.At(source), target));

        // Assert
        Assert.Equal($"Docker failed to copy '{_host.At(source)}' to '{target}' in container 'db': {reason}", exception.Message);
    }

    // In many images /bin is a link to /usr/bin. One archive cannot fill a directory and one elsewhere to which a link in it leads.
    [Fact]
    public async Task CopyToAsync_LinkInPlaceOfASubdirectory_ThrowsAndSaysHowToCopyIt()
    {
        // Arrange
        _host.Write("tree/bin/tool", "1");
        var files = new FakeFiles().AddLink("/bin", "/usr/bin").AddDirectory("/usr").AddDirectory("/usr/bin");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyToAsync(_host.At("tree"), "/"));

        // Assert
        Assert.Equal(
            $"Docker failed to copy '{_host.At("tree")}' to '/' in container 'db': '/bin' is a link to '/usr/bin'. "
            + $"Copy '{_host.At("tree/bin")}' on its own, to '/bin'.",
            exception.Message);
    }

    // The directory itself is on the disk, but one of its files would be lost.
    [Theory]
    [InlineData("data/file", "'/srv/data' is kept in memory")]
    [InlineData("etc/hosts", "Docker makes '/etc/hosts' anew at every start")]
    public async Task CopyToAsync_PartOfTheDirectoryWouldBeLost_ThrowsAndSendsNothing(string file, string reason)
    {
        // Arrange
        _host.Write($"tree/{file}", "1");
        _host.Write("tree/other", "2");
        var files = new FakeFiles(tmpfs: """{"/srv/data":""}""")
            .AddDirectory("/srv").AddDirectory("/srv/data").AddDirectory("/etc").AddFile("/etc/hosts");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => files.Container.CopyToAsync(_host.At("tree"), file.StartsWith("etc", StringComparison.Ordinal) ? "/" : "/srv"));

        // Assert
        Assert.Contains($" in container 'db': {reason}", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyToAsync_NothingGoesIntoMemory_IsSentEvenIfThereIsAMountBelow()
    {
        // Arrange
        _host.Write("tree/file", "1");
        Directory.CreateDirectory(_host.At("tree/data"));
        var files = new FakeFiles(tmpfs: """{"/srv/data":""}""").AddDirectory("/srv").AddDirectory("/srv/data").AcceptUploads();

        // Act
        await files.Container.CopyToAsync(_host.At("tree"), "/srv");

        // Assert
        Assert.Equal("file", Assert.Single(files.ReadUpload()).Name);
    }

    [Fact(Skip = "Other systems do not lock files.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task CopyToAsync_FileThatCannotBeRead_ThrowsWithItsName()
    {
        // Arrange
        var source = _host.Write("tree/locked", "1");
        await using var locked = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var log = new List<string>();
        var files = new FakeFiles(new DockerEngineOptions { Log = log.Add }).AcceptUploads();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyToAsync(_host.At("tree"), "/srv"));

        // Assert: it is not a failure of the connection.
        Assert.Equal(
            $"Docker failed to copy '{_host.At("tree")}' to '/srv' in container 'db': {exception.InnerException!.Message}", exception.Message);
        Assert.Contains(source, exception.Message, StringComparison.Ordinal);
        Assert.IsType<IOException>(exception.InnerException);
        Assert.Contains("noOverwriteDirNonDir=true: failed on this machine (", log.Last(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyToAsync_FileThatIsOpenForWriting_IsCopied()
    {
        // Arrange
        var source = _host.Write("log", "1");
        await using var open = new FileStream(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        var files = new FakeFiles().AcceptUploads();

        // Act
        await files.Container.CopyToAsync(source, "/log");

        // Assert
        Assert.Equal("1", FakeFiles.TextOf(Assert.Single(files.ReadUpload())));
    }

    // Opening a pipe waits until somebody writes to it, and the system does not know the token.
    [Fact]
    public async Task TarContent_FileThatCannotBeOpenedYet_EndsWithTheToken()
    {
        // Arrange
        using var written = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var pipe = new UploadItem("/srv/pipe", UploadItem.Readable, DateTimeOffset.UtcNow, () =>
        {
            cancellation.Cancel();
            written.Wait();
            return new MemoryStream();
        });

        // Act
        var copying = new TarContent("/srv", [pipe], "copy").CopyToAsync(new MemoryStream(), context: null, cancellation.Token);

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copying.WaitAsync(Eventually.Limit));
        written.Set();
    }

    // Somebody has written to the pipe, but nobody knows how much will come.
    [Fact]
    public async Task TarContent_StreamWithoutALength_ThrowsWithItsPath()
    {
        // Arrange
        var pipe = new UploadItem("/srv/pipe", UploadItem.Readable, DateTimeOffset.UtcNow, () => new PieceStream("1"u8.ToArray()));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => new TarContent("/srv", [pipe], "copy").CopyToAsync(new MemoryStream()));

        // Assert
        Assert.Equal("Docker failed to copy: The source of '/srv/pipe' is a pipe or a device, and not a file.", exception.Message);
    }

    // TarWriter would write the length from the header and then take the next file for a part of this one.
    [Fact]
    public async Task TarContent_FileThatGetsShorterMeanwhile_ThrowsInsteadOfMixingItWithTheNextOne()
    {
        // Arrange
        var content = new TarContent(
            "/srv",
            [
                new UploadItem("/srv/log", UploadItem.Readable, DateTimeOffset.UtcNow, () => new ShrinkingFile()),
                new UploadItem("/srv/next", UploadItem.Readable, DateTimeOffset.UtcNow, () => new MemoryStream()),
            ],
            "copy");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => content.CopyToAsync(new MemoryStream()));

        // Assert
        Assert.Equal("Docker failed to copy: The file for '/srv/log' changed its length while it was copied.", exception.Message);
    }

    private sealed class ShrinkingFile() : MemoryStream(new byte[2000])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position < 100 ? await base.ReadAsync(buffer[..Math.Min(buffer.Length, 100)], cancellationToken) : 0;
    }
}
