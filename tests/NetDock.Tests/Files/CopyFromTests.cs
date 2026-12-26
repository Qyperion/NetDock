using NetDock.Tests.Fakes;

using System.Formats.Tar;
using System.Net;

namespace NetDock.Tests.Files;

public sealed class CopyFromTests : IDisposable
{
    private const UnixFileMode OnlyForTheOwner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly HostDirectory _host = new();
    private readonly List<string> _log = [];

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task CopyFromAsync_File_ReplacesTheOneAtTheHostPath()
    {
        // Arrange
        var changed = DateTimeOffset.Parse("2026-05-01T10:00:00Z");
        var entry = FakeFiles.File("app.conf", "ключ = 1\n", OnlyForTheOwner);
        entry.ModificationTime = changed;
        var files = new FakeFiles().AddDirectory("/etc").AddLink("/etc/link", "/etc/app.conf").AddFile("/etc/app.conf").AnswerWith(entry);
        var target = _host.At("copied.conf");
        File.WriteAllText(target, "something else, which is longer");

        // Act
        await files.Container.CopyFromAsync("/etc/link", target);

        // Assert
        Assert.Equal(["HEAD /etc", "HEAD /etc/link", "HEAD /etc", "HEAD /etc/app.conf", "GET /etc/app.conf"], files.Requests);
        Assert.Equal("ключ = 1\n", File.ReadAllText(target));
        Assert.Equal(changed, File.GetLastWriteTimeUtc(target));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(OnlyForTheOwner, File.GetUnixFileMode(target));
    }

    [Fact]
    public async Task CopyFromAsync_FileIntoMissingDirectories_CreatesThem()
    {
        // Arrange
        var files = new FakeFiles().AddFile("/file").AnswerWith(FakeFiles.File("file", "1"));

        // Act: a separator at the end changes nothing.
        await files.Container.CopyFromAsync("/file", _host.At("a/b") + Path.DirectorySeparatorChar);

        // Assert
        Assert.Equal("1", File.ReadAllText(_host.At("a/b")));
    }

    [Fact]
    public async Task CopyFromAsync_Directory_IsMergedIntoTheOneAtTheHostPath()
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(
            FakeFiles.Directory("srv/"),
            FakeFiles.File("srv/file", "new"),
            FakeFiles.Directory("srv/sub/"),
            FakeFiles.File("srv/sub/дані 🚢", "2"),
            FakeFiles.File("srv/sub/empty file"),
            FakeFiles.Directory("srv/sub/empty/"));
        _host.Write("copy/file", "old");
        _host.Write("copy/sub/kept", "kept");

        // Act
        await files.Container.CopyFromAsync("/srv/", _host.At("copy"));

        // Assert
        Assert.Equal(["file", "sub", "sub/empty", "sub/empty file", "sub/kept", "sub/дані 🚢"], _host.List("copy"));
        Assert.Equal("new", File.ReadAllText(_host.At("copy/file")));
        Assert.Equal("2", File.ReadAllText(_host.At("copy/sub/дані 🚢")));
        Assert.Equal("kept", File.ReadAllText(_host.At("copy/sub/kept")));
    }

    [Fact]
    public async Task CopyFromAsync_LinksDevicesAndPipes_AreLeftOutAndInTheLog()
    {
        // Arrange
        var files = new FakeFiles(new DockerEngineOptions { Log = _log.Add }).AddDirectory("/srv").AnswerWith(
            FakeFiles.Directory("srv/"),
            FakeFiles.File("srv/file", "1"),
            // Windows does not allow the name of a file with a colon.
            FakeFiles.Link(TarEntryType.SymbolicLink, "srv/a:link", "/etc/shadow"),
            FakeFiles.Link(TarEntryType.HardLink, "srv/second name of the link", "srv/a:link"),
            new PaxTarEntry(TarEntryType.CharacterDevice, "srv/null"),
            new PaxTarEntry(TarEntryType.Fifo, "srv/pipe"));

        // Act
        await files.Container.CopyFromAsync("/srv/", _host.At("copy"));

        // Assert
        Assert.Equal(["file"], _host.List("copy"));
        Assert.Equal(
            [
                "'/srv/a:link' of container 'db' was not copied, because it is a SymbolicLink.",
                "'/srv/second name of the link' of container 'db' was not copied, because it is a HardLink.",
                "'/srv/null' of container 'db' was not copied, because it is a CharacterDevice.",
                "'/srv/pipe' of container 'db' was not copied, because it is a Fifo.",
            ],
            _log.Where(l => l.Contains("was not copied", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task CopyFromAsync_FileWithTwoNames_IsCopiedTwice()
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(
            FakeFiles.Directory("srv/"),
            FakeFiles.File("srv/first", "1"),
            FakeFiles.Link(TarEntryType.HardLink, "srv/second", "srv/first"));
        _host.Write("copy/second", "old");

        // Act
        await files.Container.CopyFromAsync("/srv", _host.At("copy"));

        // Assert
        Assert.Equal("1", File.ReadAllText(_host.At("copy/first")));
        Assert.Equal("1", File.ReadAllText(_host.At("copy/second")));
    }

    // Windows would write to a stream of the file 'a', drop the dot and the space, write to a device or into another directory.
    [Theory(Skip = "Other systems allow these names.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    [InlineData("a:b")]
    [InlineData("a.")]
    [InlineData("a ")]
    [InlineData("nul")]
    [InlineData(@"sub\a")]
    public async Task CopyFromAsync_NameThatWindowsDoesNotAllow_ThrowsWithTheName(string name)
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(
            FakeFiles.Directory("srv/"), FakeFiles.Directory("srv/sub/"), FakeFiles.File($"srv/sub/{name}", "1"));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/srv", _host.At("copy")));

        // Assert
        Assert.Equal(
            $"Docker failed to copy '/srv' of container 'db' to '{_host.At("copy")}': This system allows no file with the name 'sub/{name}'.",
            exception.Message);
        Assert.Equal(["sub"], _host.List("copy"));
    }

    [Fact(Skip = "Other systems allow such a name.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task CopyFromAsync_HostPathThatWindowsDoesNotAllow_ThrowsAndWritesNothing()
    {
        // Arrange
        var files = new FakeFiles().AddFile("/log").AnswerWith(FakeFiles.File("log", "1"));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/log", _host.At("api:1.log")));

        // Assert
        Assert.EndsWith("This system allows no file with the name 'api:1.log'.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_host.List(""));
    }

    // .NET puts this character in place of bytes that are no UTF-8, so the file would get another name.
    [Fact]
    public async Task CopyFromAsync_NameThatIsNoUtf8_ThrowsAndWritesNothing()
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(FakeFiles.Directory("srv/"), FakeFiles.File("srv/\uFFFD", "1"));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/srv", _host.At("copy")));

        // Assert
        Assert.EndsWith("The name '\uFFFD' is not in UTF-8.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_host.List("copy"));
    }

    [Fact]
    public async Task CopyFromAsync_NamesThatDifferOnlyInCase_NeverReplaceEachOther()
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(
            FakeFiles.Directory("srv/"), FakeFiles.File("srv/README", "1"), FakeFiles.File("srv/readme", "2"));

        // Act
        var exception = await Record.ExceptionAsync(() => files.Container.CopyFromAsync("/srv", _host.At("copy")));

        // Assert
        Assert.Equal("1", File.ReadAllText(_host.At("copy/README")));
        if (OperatingSystem.IsLinux())
            Assert.Equal("2", File.ReadAllText(_host.At("copy/readme")));
        else
            Assert.Equal(
                $"Docker failed to copy '/srv' of container 'db' to '{_host.At("copy")}': "
                + "This system takes 'readme' and another name for one, because they differ only in case or in the form of an accent.",
                Assert.IsType<DockerException>(exception).Message);
    }

    [Theory]
    [InlineData("srv/../outside", TarEntryType.RegularFile)]
    [InlineData("srv/sub/../../outside", TarEntryType.RegularFile)]
    [InlineData("srv/..", TarEntryType.Directory)]
    public async Task CopyFromAsync_NameThatLeadsOutOfTheHostPath_ThrowsAndWritesNothingThere(string name, TarEntryType type)
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(
            FakeFiles.Directory("srv/"), type == TarEntryType.Directory ? FakeFiles.Directory(name) : FakeFiles.File(name, "1"));

        // Act
        await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/srv", _host.At("copy")));

        // Assert
        Assert.Equal(["copy"], _host.List(""));
    }

    [Fact]
    public async Task CopyFromAsync_LinksAtTheHostPath_AreNotFollowedOutOfIt()
    {
        // Arrange
        _host.Write("outside/file", "old");
        Directory.CreateDirectory(_host.At("copy"));
        File.CreateSymbolicLink(_host.At("copy/file"), _host.At("outside/file"));
        File.CreateSymbolicLink(_host.At("copy/second"), _host.At("outside/file"));
        Directory.CreateSymbolicLink(_host.At("copy/sub"), _host.At("outside"));
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(
            FakeFiles.Directory("srv/"),
            FakeFiles.File("srv/file", "new"),
            FakeFiles.Link(TarEntryType.HardLink, "srv/second", "srv/file"),
            FakeFiles.Directory("srv/sub/"),
            FakeFiles.File("srv/sub/file", "new"));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/srv", _host.At("copy")));

        // Assert
        Assert.EndsWith($"'{_host.At("copy/sub")}' is a link, which may lead out of '{_host.At("copy")}'.", exception.Message, StringComparison.Ordinal);
        Assert.Equal("old", File.ReadAllText(_host.At("outside/file")));
        Assert.Equal("new", File.ReadAllText(_host.At("copy/file")));
        Assert.Equal("new", File.ReadAllText(_host.At("copy/second")));
    }

    // Docker names every directory before what is in it. Another program that answers in its place need not do that.
    [Theory]
    [InlineData("srv/sub/file", TarEntryType.RegularFile)]
    [InlineData("srv/sub/deep/file", TarEntryType.RegularFile)]
    [InlineData("srv/sub/file", TarEntryType.HardLink)]
    [InlineData("srv/sub/deep/", TarEntryType.Directory)]
    public async Task CopyFromAsync_LinkOnTheWayThatTheArchiveDoesNotName_IsNotFollowedEither(string name, TarEntryType type)
    {
        // Arrange
        _host.Write("outside/file", "old");
        Directory.CreateDirectory(_host.At("copy"));
        Directory.CreateSymbolicLink(_host.At("copy/sub"), _host.At("outside"));
        var entry = type switch
        {
            TarEntryType.Directory => FakeFiles.Directory(name),
            TarEntryType.HardLink => FakeFiles.Link(type, name, "srv/first"),
            _ => FakeFiles.File(name, "new"),
        };
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(FakeFiles.Directory("srv/"), FakeFiles.File("srv/first", "new"), entry);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/srv", _host.At("copy")));

        // Assert
        Assert.EndsWith($"'{_host.At("copy/sub")}' is a link, which may lead out of '{_host.At("copy")}'.", exception.Message, StringComparison.Ordinal);
        Assert.Equal(["file"], _host.List("outside"));
        Assert.Equal("old", File.ReadAllText(_host.At("outside/file")));
    }

    [Fact]
    public async Task CopyFromAsync_DirectoriesThatTheArchiveDoesNotName_AreCreated()
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(
            FakeFiles.File("srv/a/b/file", "1"), FakeFiles.Link(TarEntryType.HardLink, "srv/c/second", "srv/a/b/file"));

        // Act
        await files.Container.CopyFromAsync("/srv", _host.At("new/copy"));

        // Assert
        Assert.Equal("1", File.ReadAllText(_host.At("new/copy/a/b/file")));
        Assert.Equal("1", File.ReadAllText(_host.At("new/copy/c/second")));
    }

    [Fact]
    public async Task CopyFromAsync_HostPathIsALinkToADirectory_IsFollowed()
    {
        // Arrange
        Directory.CreateDirectory(_host.At("real"));
        Directory.CreateSymbolicLink(_host.At("link"), _host.At("real"));
        var files = new FakeFiles().AddDirectory("/srv").AnswerWith(FakeFiles.Directory("srv/"), FakeFiles.File("srv/file", "1"));

        // Act
        await files.Container.CopyFromAsync("/srv", _host.At("link"));

        // Assert
        Assert.Equal(["file"], _host.List("real"));
    }

    [Theory]
    [InlineData("/file", "directory")]
    [InlineData("/directory", "file")]
    public async Task CopyFromAsync_SomethingElseInItsPlace_ThrowsAndLeavesIt(string source, string target)
    {
        // Arrange
        Directory.CreateDirectory(_host.At("directory"));
        _host.Write("file", "old");
        var files = new FakeFiles().AddDirectory("/directory").AddFile("/file").AnswerWith(
            source == "/file" ? FakeFiles.File("file", "1") : FakeFiles.Directory("directory/"));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync(source, _host.At(target)));

        // Assert
        Assert.Equal(
            $"Docker failed to copy '{source}' of container 'db' to '{_host.At(target)}': {Assert.IsType<IOException>(exception.InnerException).Message}",
            exception.Message);
        Assert.Equal(["directory", "file"], _host.List(""));
        Assert.Equal("old", File.ReadAllText(_host.At("file")));
    }

    // As with docker cp, which takes the directory for the place into which the file goes.
    [Fact]
    public async Task CopyFromAsync_FileToTheRootDirectory_ThrowsAndSaysWhatThePathIsFor()
    {
        // Arrange
        var root = Path.GetPathRoot(_host.At(""))!;
        var files = new FakeFiles().AddFile("/file").AnswerWith(FakeFiles.File("file", "1"));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/file", root));

        // Assert
        Assert.EndsWith($"'{root}' is a directory, and the path has to name the file itself.", exception.Message, StringComparison.Ordinal);
    }

    [Fact(Skip = "Elsewhere the root always exists.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task CopyFromAsync_FileToADriveThatDoesNotExist_Throws()
    {
        // Arrange
        var drive = Enumerable.Range('A', 26).Select(c => $@"{(char)c}:\").Last(d => !Directory.Exists(d));
        var files = new FakeFiles().AddFile("/file").AnswerWith(FakeFiles.File("file", "1"));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/file", drive));

        // Assert
        Assert.StartsWith($"Docker failed to copy '/file' of container 'db' to '{drive}': ", exception.Message, StringComparison.Ordinal);
    }

    // A directory, a link, a device, a pipe, a socket, a character device and something irregular have bits of their own.
    [Theory]
    [InlineData(1u << 26)]
    [InlineData(1u << 25)]
    [InlineData(1u << 24)]
    [InlineData(1u << 26 | 1 << 21)]
    [InlineData(1u << 19)]
    public async Task CopyFromAsync_NeitherAFileNorADirectory_Throws(uint kind)
    {
        // Arrange
        var files = new FakeFiles().Add("/special", kind);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/special", _host.At("copy")));

        // Assert
        Assert.EndsWith("'/special' is neither a file nor a directory.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_host.List(""));
    }

    [Theory]
    [InlineData("/missing", "'/missing' does not exist.", HttpStatusCode.NotFound)]
    [InlineData("/dangling", "'/nowhere' does not exist.", HttpStatusCode.NotFound)]
    [InlineData("/mem", "'/mem' is kept in memory", null)]
    [InlineData("/mem/file", "'/mem' is kept in memory", null)]
    [InlineData("/proc/cpuinfo", "'/proc' is kept in memory", null)]
    [InlineData("/srv", "'/srv/data' is kept in memory", null)]
    [InlineData("/", "'/dev' is kept in memory", null)]
    public async Task CopyFromAsync_NothingThatTheEngineCanRead_ThrowsAndCreatesNothing(string path, string reason, HttpStatusCode? status)
    {
        // Arrange
        var files = new FakeFiles(tmpfs: """{"/mem":"","/srv/data":""}""")
            .AddLink("/dangling", "/nowhere")
            .AddDirectory("/mem").AddDirectory("/srv").AddDirectory("/srv/data").AddDirectory("/proc");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync(path, _host.At("copy")));

        // Assert
        Assert.StartsWith(
            $"Docker failed to copy '{path}' of container 'db' to '{_host.At("copy")}': {reason}", exception.Message, StringComparison.Ordinal);
        Assert.Equal(status, exception.StatusCode);
        Assert.Empty(_host.List(""));
        Assert.DoesNotContain(files.Requests, r => r.StartsWith("GET", StringComparison.Ordinal));
    }

    // An engine that fails in the middle can only end the archive too early.
    [Theory]
    [InlineData(100)]
    [InlineData(2500)]
    [InlineData(3500)]
    public async Task CopyFromAsync_ArchiveWithoutItsEnd_NeverPassesForAWholeOne(int length)
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/srv");
        var archive = FakeFiles.ArchiveOf(
            FakeFiles.Directory("srv/"), FakeFiles.File("srv/file", new string('x', 1500)), FakeFiles.File("srv/next", "1"));
        files.Download = new PieceStream(archive[..length]);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/srv", _host.At("copy")));

        // Assert
        Assert.StartsWith($"Docker failed to copy '/srv' of container 'db' to '{_host.At("copy")}': ", exception.Message, StringComparison.Ordinal);
    }

    // The engine learns the length of a file first and then reads it. If the file is a log that is emptied just then, the archive ends in its
    // middle.
    [Fact]
    public async Task CopyFromAsync_FileBecomesShorterMeanwhile_ThrowsWithItsNameAndTheReason()
    {
        // Arrange
        var archive = FakeFiles.ArchiveOf(FakeFiles.Directory("logs/"), FakeFiles.File("logs/a.log", new string('x', 2_000)));
        var files = new FakeFiles().AddDirectory("/logs");
        files.Download = new PieceStream(archive[..4_000]);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/logs", _host.At("logs")));

        // Assert
        Assert.EndsWith(
            ": what the engine sent ends too early, after the beginning of 'logs/a.log'. Perhaps a file became shorter while it was read.",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyFromAsync_NoArchive_Throws()
    {
        // Arrange
        var files = new FakeFiles().AddFile("/file");
        files.Download = new PieceStream(Enumerable.Repeat((byte)'x', 1024).ToArray());

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/file", _host.At("copy")));

        // Assert
        Assert.StartsWith($"Docker failed to copy '/file' of container 'db' to '{_host.At("copy")}': ", exception.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidDataException>(exception.InnerException);
    }

    [Fact(Skip = "The root user may write to it elsewhere.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task CopyFromAsync_FileThatMayNotBeReplaced_Throws()
    {
        // Arrange
        var target = new FileInfo(_host.Write("copy", "old")) { IsReadOnly = true };
        var files = new FakeFiles().AddFile("/file").AnswerWith(FakeFiles.File("file", "1"));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.CopyFromAsync("/file", target.FullName));

        // Assert
        Assert.IsType<UnauthorizedAccessException>(exception.InnerException);
        target.IsReadOnly = false;
    }

    [Fact]
    public async Task CopyFromAsync_EmptyHostPath_ThrowsAndSendsNothing()
    {
        // Arrange
        var files = new FakeFiles();

        // Act
        await Assert.ThrowsAsync<ArgumentException>("hostPath", () => files.Container.CopyFromAsync("/srv", ""));

        // Assert
        Assert.Empty(files.Engine.Requests);
    }
}
