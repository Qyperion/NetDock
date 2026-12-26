using NetDock.IntegrationTests.Infrastructure;

using System.Security.Cryptography;

namespace NetDock.IntegrationTests.Files;

public sealed class CopyTests(EngineFixture docker) : IDisposable
{
    private readonly DirectoryInfo _host = Directory.CreateTempSubdirectory("copy ");

    public void Dispose() => _host.Delete(recursive: true);

    [Fact]
    public async Task CopyToAsync_DirectoryBeforeTheFirstStart_IsThereWhenTheProcessStarts()
    {
        // Arrange
        Write("site/index.html", "hello");
        Write("site/дані та інше/файл 🚢.txt", "1");
        _host.CreateSubdirectory("site/empty");
        await using var container = await DockerCommand.CreateContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "cd /srv/www/site && cat index.html && find . | sort && stat -c %u:%g . index.html empty");

        // Act
        await container.CopyToAsync(At("site"), "/srv/www/site");
        await container.StartAsync();

        // Assert
        await DockerCommand.RunAsync("wait", container.Id);
        string[] expected = ["hello.", "./empty", "./index.html", "./дані та інше", "./дані та інше/файл 🚢.txt", "0:0", "0:0", "0:0"];
        Assert.Equal(expected, (await DockerCommand.RunAsync("logs", container.Id)).Split('\n'));
    }

    // docker cp gives such a directory to the root user, and the process that owned it can no longer write there.
    [Fact]
    public async Task CopyToAsync_DirectoryThatExists_LeavesItToItsOwner()
    {
        // Arrange
        Write("tree/data/new", "new");
        Write("tree/data/replaced", "new");
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        const string script = "mkdir -p /srv/data && cd /srv/data && echo old | tee replaced > kept && chmod 700 . && chown 1234:5678 .";
        await DockerCommand.RunAsync("exec", container.Id, "sh", "-c", script);

        // Act
        await container.CopyToAsync(At("tree"), "/srv");

        // Assert
        Assert.Equal(
            "700 1234:5678 /srv/data\nkept old\nnew new\nreplaced new",
            await DockerCommand.RunAsync(
                "exec", container.Id, "sh", "-c", "cd /srv/data; stat -c '%a %u:%g /srv/data' .; for f in *; do echo $f $(cat $f); done"));
    }

    [Fact]
    public async Task CopyFromAsync_DirectoryOfAStoppedContainer_HasItsFiles()
    {
        // Arrange
        const string script =
            """
            mkdir -p /out/sub/empty && cd /out && echo 1 > file && echo 2 > 'sub/дані 🚢' && chmod 600 file
            ln file second && ln -s /etc/passwd link && mkfifo pipe
            """;
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sh", "-c", script);
        await DockerCommand.RunAsync("wait", container.Id);

        // Act
        await container.CopyFromAsync("/out", At("copy"));

        // Assert
        Assert.Equal(
            ["file", "second", "sub", "sub/empty", "sub/дані 🚢"],
            new DirectoryInfo(At("copy")).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
                .Select(i => Path.GetRelativePath(At("copy"), i.FullName).Replace('\\', '/'))
                .Order(StringComparer.Ordinal));
        Assert.Equal("1\n", await File.ReadAllTextAsync(At("copy/file")));
        Assert.Equal("1\n", await File.ReadAllTextAsync(At("copy/second")));
        Assert.Equal("2\n", await File.ReadAllTextAsync(At("copy/sub/дані 🚢")));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(At("copy/file")));
    }

    [Fact]
    public async Task CopyToAsync_AndBack_KeepsEveryByteOfALargeFile()
    {
        // Arrange
        var content = RandomNumberGenerator.GetBytes(24 * 1024 * 1024 + 1);
        await File.WriteAllBytesAsync(At("large"), content);
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");

        // Act
        await container.CopyToAsync(At("large"), "/srv/large");
        await container.CopyFromAsync("/srv/large", At("back"));

        // Assert
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        Assert.Equal($"{hash}  /srv/large", await DockerCommand.RunAsync("exec", container.Id, "sha256sum", "/srv/large"));
        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(At("back")))));
    }

    // The engine finds the conflict when most of the archive is still on this side, and then it reads no more.
    [Fact]
    public async Task CopyToAsync_EngineRefusesInTheMiddle_ThrowsWithItsReason()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "mkdir", "-p", "/srv/large");
        Directory.CreateDirectory(At("tree"));
        await File.WriteAllBytesAsync(At("tree/large"), new byte[24 * 1024 * 1024]);
        await DockerCommand.RunAsync("wait", container.Id);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => container.CopyToAsync(At("tree"), "/srv").WaitAsync(Eventually.Limit));

        // Assert
        Assert.NotNull(exception.StatusCode);
        Assert.StartsWith(
            $"Docker failed to copy '{At("tree")}' to '/srv' in container '{container.Name}': ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("cannot overwrite directory", exception.Message, StringComparison.Ordinal);
    }

    private string At(string path) => Path.Combine(_host.FullName, path.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), content);
    }
}
