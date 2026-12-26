using NetDock.IntegrationTests.Infrastructure;

using System.Net;
using System.Text;

namespace NetDock.IntegrationTests.Files;

public sealed class FileContentTests(EngineFixture docker)
{
    private const UnixFileMode RunnableByTheOwner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    [Fact]
    public async Task WriteFileAsync_BeforeTheFirstStart_IsThereWhenTheProcessStarts()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "/opt/app/run.sh && cd /opt/app && stat -c '%n %a %u:%g' . run.sh app.conf");

        // Act
        await container.WriteFileAsync("/opt/app/app.conf", "ключ = \"$HOME\"\n");
        await container.WriteFileAsync("/opt/app/run.sh", "#!/bin/sh\ncat /opt/app/app.conf\n", RunnableByTheOwner);
        await container.StartAsync();

        // Assert
        await DockerCommand.RunAsync("wait", container.Id);
        Assert.Equal(
            "ключ = \"$HOME\"\n. 755 0:0\nrun.sh 700 0:0\napp.conf 644 0:0",
            await DockerCommand.RunAsync("logs", container.Id));
    }

    [Fact]
    public async Task WriteFileAsync_RunningContainer_ReplacesTheFileToWhichALinkLeads()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "alpine", "sleep", "600");
        await DockerCommand.RunAsync(
            "exec", container.Id, "sh", "-c", "echo 'old and longer' > /srv/real && ln -s /srv /linked && ln -s real /srv/link");

        // Act
        await container.WriteFileAsync("/linked/link", "new\n");

        // Assert
        Assert.Equal("new", await DockerCommand.RunAsync("exec", container.Id, "cat", "/srv/real"));
        Assert.Equal("real", await DockerCommand.RunAsync("exec", container.Id, "readlink", "/srv/link"));
    }

    [Fact]
    public async Task WriteFileAsync_VolumeOfAReadOnlyContainer_IsInTheVolumeAndNowhereElse()
    {
        // Arrange
        await using var container = await DockerCommand.CreateContainerAsync(
            docker.Engine, "--read-only", "--volume", "/data", "alpine", "cat", "/data/new/file");

        // Act
        await container.WriteFileAsync("/data/new/file", "in the volume");
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.WriteFileAsync("/etc/file", "x"));
        await container.StartAsync();

        // Assert
        await DockerCommand.RunAsync("wait", container.Id);
        Assert.Equal("in the volume", await DockerCommand.RunAsync("logs", container.Id));
        Assert.Equal(
            $"Docker failed to write '/etc/file' in container '{container.Name}': container rootfs is marked read-only", exception.Message);
        Assert.NotNull(exception.StatusCode);
    }

    [Fact]
    public async Task WriteFileAsync_FileSystemInMemory_ThrowsInsteadOfLosingTheFile()
    {
        // Arrange: in alpine /var/run is a link to /run, so there the tmpfs is really mounted.
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "--tmpfs", "/var/run", "--mount", "type=tmpfs,destination=/mounted", "alpine", "sleep", "600");
        (string Path, string Mount)[] cases = [("/var/run/file", "/run"), ("/run/file", "/run"), ("/mounted/file", "/mounted"), ("/dev/shm/file", "/dev")];
        await DockerCommand.RunAsync(["exec", container.Id, "touch", .. cases.Select(c => c.Path)]);

        foreach (var (path, mount) in cases)
        {
            // Act
            var writing = await Assert.ThrowsAsync<DockerException>(() => container.WriteFileAsync(path, "x"));
            var reading = await Assert.ThrowsAsync<DockerException>(() => container.ReadFileAsync(path));

            // Assert
            Assert.Contains($"'{mount}' is kept in memory", writing.Message, StringComparison.Ordinal);
            Assert.Contains($"'{mount}' is kept in memory", reading.Message, StringComparison.Ordinal);
        }
    }

    // In alpine /var/run is a link to /run. A tmpfs on /var hides it, and then /var/run is a directory in memory.
    [Fact]
    public async Task WriteFileAsync_LinkHiddenByATmpfs_ThrowsInsteadOfWritingElsewhere()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "--tmpfs", "/var", "alpine", "sleep", "600");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.WriteFileAsync("/var/run/file", "x"));

        // Assert
        Assert.Contains("'/var' is kept in memory", exception.Message, StringComparison.Ordinal);
        Assert.Equal("", await DockerCommand.RunAsync("exec", container.Id, "sh", "-c", "ls /run | grep file || true"));
    }

    [Fact]
    public async Task WriteFileAsync_VolumeInsideATmpfs_IsSeenByTheProcess()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "--tmpfs", "/run", "--volume", "/var/run/data", "alpine", "sleep", "600");

        // Act
        await container.WriteFileAsync("/var/run/data/file", "in the volume");

        // Assert
        Assert.Equal("in the volume", await DockerCommand.RunAsync("exec", container.Id, "cat", "/run/data/file"));
    }

    [Fact]
    public async Task ReadFileAsync_StoppedContainer_ReturnsWhatItsProcessHasWritten()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "echo 'готово' > /srv/result && ln -s /srv/result /link && touch /srv/empty");
        await DockerCommand.RunAsync("wait", container.Id);

        // Act
        var result = await container.ReadFileAsync("/link");
        var empty = await container.ReadFileAsync("/srv/empty");
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.ReadFileAsync("/srv/missing"));

        // Assert
        Assert.Equal("готово\n", Encoding.UTF8.GetString(result));
        Assert.Empty(empty);
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
    }
}
