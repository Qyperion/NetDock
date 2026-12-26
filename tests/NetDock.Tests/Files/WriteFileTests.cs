using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Formats.Tar;
using System.Net;

namespace NetDock.Tests.Files;

public sealed class WriteFileTests
{
    [Fact]
    public async Task WriteFileAsync_Text_SendsOneReadableFileOfTheRootUser()
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/etc").AcceptUploads();

        // Act
        await files.Container.WriteFileAsync("/etc/app.conf", "ключ = 1\n");

        // Assert
        Assert.Equal(["HEAD /etc", "HEAD /etc/app.conf", "PUT /etc/&noOverwriteDirNonDir=true"], files.Requests);
        var entry = Assert.Single(files.ReadUpload());
        Assert.Equal((TarEntryType.RegularFile, "app.conf", 0, 0), (entry.EntryType, entry.Name, entry.Uid, entry.Gid));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead, entry.Mode);
        Assert.Equal("ключ = 1\n", FakeFiles.TextOf(entry));
        Assert.InRange(entry.ModificationTime, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task WriteFileAsync_NoText_FailsTheTaskAndNotTheCall()
    {
        // Arrange
        var files = new FakeFiles();

        // Act
        var writing = files.Container.WriteFileAsync("/etc/app.conf", (string)null!);

        // Assert
        await Assert.ThrowsAsync<ArgumentNullException>("content", () => writing);
        Assert.Empty(files.Engine.Requests);
    }

    [Fact]
    public async Task WriteFileAsync_BytesWithAMode_AreSentAsTheyAre()
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/etc").AcceptUploads();
        byte[] content = [0, 255, 13, 10];
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.SetUser;

        // Act
        await files.Container.WriteFileAsync("/etc/key", content, mode);

        // Assert
        var entry = Assert.Single(files.ReadUpload());
        var written = new byte[entry.Length];
        await entry.DataStream!.ReadExactlyAsync(written);
        Assert.Equal(content, written);
        Assert.Equal(mode, entry.Mode);
    }

    [Theory]
    [InlineData("/srv/new/dir/file", "/srv/", "new/dir/file")]
    [InlineData("/new/file", "/", "new/file")]
    [InlineData("/file", "/", "file")]
    [InlineData("//srv//file/", "/srv/", "file")]
    [InlineData("/var/run/file", "/run/", "file")]
    [InlineData("/etc/link", "/etc/", "file")]
    [InlineData("/etc/dangling", "/srv/", "missing/file")]
    public async Task WriteFileAsync_PathWithLinksAndMissingDirectories_GoesToTheLastDirectoryThatExists(string path, string directory, string name)
    {
        // Arrange
        var files = new FakeFiles()
            .AddDirectory("/srv").AddDirectory("/run").AddDirectory("/var").AddLink("/var/run", "/run")
            .AddDirectory("/etc").AddFile("/etc/file").AddLink("/etc/link", "/etc/file").AddLink("/etc/dangling", "/srv/missing/file")
            .AcceptUploads();

        // Act
        await files.Container.WriteFileAsync(path, "x");

        // Assert
        Assert.Equal($"PUT {directory}&noOverwriteDirNonDir=true", files.Requests.Last());
        Assert.Equal(name, Assert.Single(files.ReadUpload()).Name);
    }

    [Theory]
    [InlineData("/etc", "'/etc' is a directory, and the path has to name the file itself.")]
    [InlineData("/", "'/' is a directory, and the path has to name the file itself.")]
    [InlineData("/etc/file/below", "'/etc/file' is not a directory.")]
    public async Task WriteFileAsync_SomethingElseInItsPlace_ThrowsAndSendsNothing(string path, string reason)
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/etc").AddFile("/etc/file");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.WriteFileAsync(path, "x"));

        // Assert
        Assert.Equal($"Docker failed to write '{path}' in container 'db': {reason}", exception.Message);
    }

    // The engine would put the file under the mount and report success, and no process would ever see it.
    [Theory]
    [InlineData("/proc/file", "/proc")]
    [InlineData("/sys/fs/file", "/sys")]
    [InlineData("/dev/shm/file", "/dev")]
    [InlineData("/mem/file", "/mem")]
    [InlineData("/mem/missing/file", "/mem")]
    [InlineData("/link/file", "/mem")]
    [InlineData("/mounted/file", "/mounted")]
    [InlineData("/var/run/file", "/run")]
    [InlineData("/run/file", "/run")]
    [InlineData("/data/mem/file", "/data/mem")]
    public async Task WriteFileAsync_FileSystemInMemory_ThrowsAndSendsNothing(string path, string mount)
    {
        // Arrange
        var files = new FakeFiles(
            tmpfs: """{"/mem/":"","/var/run":"size=1m","/data/mem":""}""",
            mounts: """[{"Type":"tmpfs","Destination":"/mounted"},{"Type":"volume","Destination":"/data"}]""")
            .AddDirectory("/proc").AddDirectory("/sys").AddDirectory("/dev").AddDirectory("/dev/shm").AddDirectory("/mem").AddLink("/link", "/mem")
            .AddDirectory("/var").AddLink("/var/run", "/run").AddDirectory("/run").AddDirectory("/data");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.WriteFileAsync(path, "x"));

        // Assert
        Assert.Equal(
            $"Docker failed to write '{path}' in container 'db': '{mount}' is kept in memory, and only processes of the container see its files. "
            + "Take another directory, and copy between the two with ExecuteAsync while the container runs.",
            exception.Message);
        Assert.Null(exception.StatusCode);
    }

    // The image has a link there, but a process sees only an empty directory.
    [Theory]
    [InlineData("/var/run/file")]
    [InlineData("/var/run/app/file")]
    [InlineData("/link/run/file")]
    public async Task WriteFileAsync_LinkBelowAMountInMemory_IsNotFollowed(string path)
    {
        // Arrange
        var files = new FakeFiles(tmpfs: """{"/var":""}""")
            .AddDirectory("/var").AddLink("/var/run", "/run").AddDirectory("/run").AddLink("/link", "/var");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.WriteFileAsync(path, "x"));

        // Assert
        Assert.Contains("'/var' is kept in memory", exception.Message, StringComparison.Ordinal);
    }

    // The order of the mounts in the answer means nothing. The one on /var hides the link through which the other one would lead.
    [Fact]
    public async Task WriteFileAsync_MountInsideOfAnother_IsWhereTheOuterOneLeavesIt()
    {
        // Arrange
        var files = new FakeFiles(tmpfs: """{"/var/run/app":"","/var":""}""")
            .AddDirectory("/var").AddLink("/var/run", "/run").AddDirectory("/run").AddDirectory("/run/app").AcceptUploads();

        // Act
        await files.Container.WriteFileAsync("/run/app/file", "x");

        // Assert
        Assert.Equal("file", Assert.Single(files.ReadUpload()).Name);
    }

    [Theory]
    [InlineData("/data/file")]
    [InlineData("/run/volume/file")]
    [InlineData("/var/run/volume/file")]
    [InlineData("/mem/volume/file")]
    [InlineData("/dev/bound/file")]
    [InlineData("/memory/file")]
    public async Task WriteFileAsync_MountFromTheDisk_IsWritten(string path)
    {
        // Arrange
        var files = new FakeFiles(
            tmpfs: """{"/mem":"","/run":""}""",
            mounts: """
                [
                    {"Type":"volume","Destination":"/data"},{"Type":"volume","Destination":"/mem/volume"},{"Type":"bind","Destination":"/dev/bound"},
                    {"Type":"volume","Destination":"/var/run/volume"}
                ]
                """)
            .AddDirectory("/var").AddLink("/var/run", "/run").AddDirectory("/run").AddDirectory("/run/volume")
            .AddDirectory("/data").AddDirectory("/memory").AddDirectory("/mem").AddDirectory("/mem/volume")
            .AddDirectory("/dev").AddDirectory("/dev/bound")
            .AcceptUploads();

        // Act
        await files.Container.WriteFileAsync(path, "x");

        // Assert
        Assert.Equal("file", Assert.Single(files.ReadUpload()).Name);
    }

    // Before the first start the engine accepts them, and then its own files hide them.
    [Theory]
    [InlineData("/etc/hosts")]
    [InlineData("/etc/hostname")]
    [InlineData("/etc/resolv.conf")]
    public async Task WriteFileAsync_FileThatDockerMakes_ThrowsAndSendsNothing(string path)
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/etc").AddFile(path);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.WriteFileAsync(path, "x"));

        // Assert
        Assert.Equal(
            $"Docker failed to write '{path}' in container 'db': Docker makes '{path}' anew at every start. "
            + "ContainerOptions.ConfigureRequest can set ExtraHosts, Hostname and Dns.",
            exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("etc/app.conf")]
    [InlineData(@"C:\app.conf")]
    [InlineData("/etc/../app.conf")]
    [InlineData("/etc/./app.conf")]
    [InlineData("/etc/.")]
    public async Task WriteFileAsync_PathThatIsNotAbsolute_ThrowsAndSendsNothing(string path)
    {
        // Arrange
        var files = new FakeFiles();

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("containerPath", () => files.Container.WriteFileAsync(path, "x"));

        // Assert
        Assert.StartsWith($"'{path}' is no absolute path in a container", exception.Message, StringComparison.Ordinal);
        Assert.Empty(files.Engine.Requests);
    }

    [Fact]
    public async Task WriteFileAsync_EngineRefuses_ThrowsWithItsReason()
    {
        // Arrange
        var files = new FakeFiles().AddDirectory("/etc");
        files.Engine.Answer(
            HttpMethod.Put, "containers/c1/archive", HttpStatusCode.BadRequest, """{"message":"container rootfs is marked read-only"}""");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.WriteFileAsync("/etc/app.conf", "x"));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("Docker failed to write '/etc/app.conf' in container 'db': container rootfs is marked read-only", exception.Message);
    }

    // For example a link that leads to itself. An answer to HEAD never has a body with the reason.
    [Fact]
    public async Task WriteFileAsync_EngineCannotFollowThePath_ThrowsWithThePath()
    {
        // Arrange: the answer to the second question.
        var files = new FakeFiles().AddDirectory("/etc");
        files.Engine.Answer(HttpMethod.Head, "containers/c1/archive", HttpStatusCode.InternalServerError);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => files.Container.WriteFileAsync("/etc/loop/file", "x"));

        // Assert
        Assert.Equal(
            "Docker failed to write '/etc/loop/file' in container 'db': the engine cannot look for '/etc/loop' and gives no reason. A link may "
            + "lead to itself, or a name may be too long.",
            exception.Message);
        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
    }

    [Fact]
    public async Task WriteFileAsync_LongerThanTheRequestTimeout_WaitsForTheEnd()
    {
        // Arrange
        var files = new FakeFiles(new DockerEngineOptions { RequestTimeout = TimeSpan.FromMilliseconds(500) }).AddDirectory("/etc");
        files.Engine.Answer(HttpMethod.Put, "containers/c1/archive", async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            return FakeEngineHandler.CreateResponse(HttpStatusCode.OK);
        });

        // Act
        await files.Container.WriteFileAsync("/etc/app.conf", "x");

        // Assert
        Assert.Single(files.ReadUpload());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not Base64")]
    [InlineData("bm8gSlNPTg==")]
    [InlineData("e30=")]
    public async Task WriteFileAsync_AnswerWithoutTheStatOfAPath_Throws(string? stat)
    {
        // Arrange
        var handler = new FakeEngineHandler()
            .Answer(HttpMethod.Get, "containers/c1/json", HttpStatusCode.OK, FakeEngineHandler.Inspection())
            .Answer(HttpMethod.Head, "containers/c1/archive", (_, _) =>
            {
                var answer = FakeEngineHandler.CreateResponse(HttpStatusCode.OK);
                if (stat is not null)
                    answer.Headers.Add("X-Docker-Container-Path-Stat", stat);

                return Task.FromResult(answer);
            });

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => new DockerContainer(handler.CreateEngine(), "c1", "db").WriteFileAsync("/etc/app.conf", "x"));

        // Assert
        Assert.StartsWith(
            "Docker failed to write '/etc/app.conf' in container 'db': unexpected answer. ", exception.Message, StringComparison.Ordinal);
    }
}
