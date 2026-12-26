using NetDock.Images;
using NetDock.IntegrationTests.Infrastructure;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NetDock.IntegrationTests.Images;

public sealed class BuildImageTests(EngineFixture docker)
{
    [Fact]
    public async Task BuildImageAsync_Arguments_ReachTheDockerfileUnchanged()
    {
        // Arrange
        using var context = new BuildContext
        {
            ["Dockerfile"] = $"""
                {BuildContext.FromScratch}
                ARG PLAIN
                ARG EMPTY=default
                ARG SECRET
                ARG EMPTY_SECRET=default
                LABEL plain=$PLAIN empty=$EMPTY secret=$SECRET empty-secret=$EMPTY_SECRET
                """,
        };
        var options = new ImageBuildOptions
        {
            Tag = TestRun.UniqueName("image"),
            ContextPath = context.DirectoryPath,
            Arguments = { ["PLAIN"] = "два \"слова\" $HOME C:\\dir\\", ["EMPTY"] = "" },
            SecretArguments = { ["SECRET"] = "ще \"два\" $HOME C:\\dir\\", ["EMPTY_SECRET"] = "" },
        };

        // Act
        await docker.Engine.BuildImageAsync(options);

        // Assert
        var labels = await LabelsAsync(options.Tag);
        Assert.Equal(options.Arguments["PLAIN"], labels["plain"]);
        Assert.Equal(options.SecretArguments["SECRET"], labels["secret"]);
        Assert.Equal("", labels["empty"]);
        Assert.Equal("", labels["empty-secret"]);
    }

    [Fact]
    public async Task BuildImageAsync_TwoBuildsWithOneTag_ReturnTheIdsOfTheirOwnImages()
    {
        // Arrange
        using var context = new BuildContext();
        var options = new ImageBuildOptions { Tag = TestRun.UniqueName("image"), ContextPath = context.DirectoryPath };
        foreach (var text in new[] { "first", "second" })
        {
            context["Dockerfile"] = $"FROM alpine\nLABEL {TestRun.Label}\nCMD [\"echo\", \"{text}\"]\n";

            // Act
            var id = (await docker.Engine.BuildImageAsync(options)).Id;

            // Assert
            Assert.Equal(await DockerCommand.RunAsync("image", "inspect", "--format", "{{.Id}}", options.Tag), id);
            Assert.Equal(text, await TestContainer.RunAsync(docker.Engine, TestContainer.Options() with { Image = id }));
        }
    }

    [Fact]
    public async Task DisposeAsync_BuiltImage_IsRemovedAndAnotherTagIsKept()
    {
        // Arrange
        using var context = new BuildContext { ["Dockerfile"] = BuildContext.FromScratch };
        ImageBuildOptions Options() => new() { Tag = TestRun.UniqueName("image"), ContextPath = context.DirectoryPath };
        var (first, second) = (Options(), Options());

        // Act
        await using (await docker.Engine.BuildImageAsync(first))
            await docker.Engine.BuildImageAsync(second);

        // Assert
        Assert.Equal("", await DockerCommand.RunAsync("image", "ls", "--quiet", first.Tag));
        Assert.NotEqual("", await DockerCommand.RunAsync("image", "ls", "--quiet", second.Tag));
    }

    [Fact]
    public async Task BuildImageAsync_NestedDockerfile_CopiesFromTheContextWithoutIgnoredFiles()
    {
        // Arrange
        using var context = new BuildContext
        {
            ["Dockerfile"] = "FROM scratch\nCOPY this-is-the-wrong-file /\n",
            ["docker files/Api.Dockerfile"] = $"{BuildContext.FromScratch}COPY . /files/\n",
            [".dockerignore"] = "**/*.log\ndocker files\n",
            ["src/app.txt"] = "app",
            ["src/app.log"] = "ignored",
        };
        var tag = TestRun.UniqueName("image");

        // Act
        await docker.Engine.BuildImageAsync(
            new ImageBuildOptions { Tag = tag, ContextPath = context.DirectoryPath, Dockerfile = "docker files/Api.Dockerfile" });

        // Assert
        using var copy = new BuildContext();
        await using var container = await DockerCommand.CreateContainerAsync(docker.Engine, tag, "none");
        await DockerCommand.RunAsync("cp", $"{container.Id}:/files", copy.DirectoryPath);
        var files = Directory.GetFiles(copy.DirectoryPath, "*", SearchOption.AllDirectories);
        Assert.Equal(
            ["files/.dockerignore", "files/Dockerfile", "files/src/app.txt"],
            files.Select(f => Path.GetRelativePath(copy.DirectoryPath, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task BuildImageAsync_Target_BuildsThatStage()
    {
        // Arrange
        using var context = new BuildContext
        {
            ["Dockerfile"] = $"FROM alpine AS tests\nLABEL {TestRun.Label} stage=tests\nFROM alpine\nLABEL {TestRun.Label} stage=last\n",
        };
        var options = new ImageBuildOptions { Tag = TestRun.UniqueName("image"), ContextPath = context.DirectoryPath, Target = "tests" };

        // Act
        await docker.Engine.BuildImageAsync(options);

        // Assert
        Assert.Equal("tests", (await LabelsAsync(options.Tag))["stage"]);
    }

    [Fact]
    public async Task BuildImageAsync_Secret_IsAFileOfTheBuildAndNotInTheHistoryOfTheImage()
    {
        // Arrange
        const string token = "два \"слова\" $HOME C:\\dir\\\nand a line";
        using var context = new BuildContext
        {
            // The digest shows that the value is right and does not tell it.
            ["Dockerfile"] = $"FROM alpine\nLABEL {TestRun.Label}\nRUN --mount=type=secret,id=feed-token sha256sum /run/secrets/feed-token > /digest\n",
        };
        var options = new ImageBuildOptions
        {
            Tag = TestRun.UniqueName("image"),
            ContextPath = context.DirectoryPath,
            Secrets = { ["feed-token"] = token },
        };

        // Act
        var image = await docker.Engine.BuildImageAsync(options);

        // Assert
        var digest = await TestContainer.RunAsync(docker.Engine, TestContainer.Options("cat", "/digest") with { Image = image.Id });
        Assert.StartsWith(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))), digest, StringComparison.Ordinal);
        var history = await DockerCommand.RunAsync("history", "--no-trunc", image.Id);
        Assert.Contains("sha256sum /run/secrets/feed-token", history, StringComparison.Ordinal);
        Assert.DoesNotContain("слова", history, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildImageAsync_FailingDockerfile_ThrowsWithTheReasonAndWithoutTheSecret()
    {
        // Arrange
        using var context = new BuildContext { ["Dockerfile"] = "FROM scratch\nARG SECRET\nCOPY $SECRET /\n" };
        var options = new ImageBuildOptions
        {
            Tag = TestRun.UniqueName("image"),
            ContextPath = context.DirectoryPath,
            SecretArguments = { ["SECRET"] = "t0ken \"in quotes\" \\ and more" },
        };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.BuildImageAsync(options));

        // Assert
        Assert.StartsWith($"Docker failed to build image '{options.Tag}': exit code 1.\n", exception.Message, StringComparison.Ordinal);
        Assert.Contains("COPY *** /", exception.Message, StringComparison.Ordinal);
        Assert.Contains("\"/***\": not found", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("t0ken", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildImageAsync_TagThatLooksLikeAnOption_IsRefusedAsATag()
    {
        // Arrange
        using var context = new BuildContext { ["Dockerfile"] = BuildContext.FromScratch };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => docker.Engine.BuildImageAsync(new ImageBuildOptions { Tag = "--help", ContextPath = context.DirectoryPath }));

        // Assert
        Assert.Contains("invalid tag \"--help\"", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildImageAsync_SeveralAtTheSameTime_EachHasItsOwnArguments()
    {
        // Arrange
        using var context = new BuildContext
        {
            ["Dockerfile"] = $"{BuildContext.FromScratch}ARG NAME\nARG SECRET\nLABEL name=$NAME secret=$SECRET\nCOPY data.txt /\n",
            ["data.txt"] = "data",
        };
        var tags = Enumerable.Range(1, 4).Select(_ => TestRun.UniqueName("image")).ToArray();

        // Act
        await Task.WhenAll(tags.Select(t => docker.Engine.BuildImageAsync(new ImageBuildOptions
        {
            Tag = t,
            ContextPath = context.DirectoryPath,
            Arguments = { ["NAME"] = t },
            SecretArguments = { ["SECRET"] = $"secret of {t}" },
        })));

        // Assert
        foreach (var tag in tags)
        {
            var labels = await LabelsAsync(tag);
            Assert.Equal(tag, labels["name"]);
            Assert.Equal($"secret of {tag}", labels["secret"]);
        }
    }

    [Fact]
    public async Task BuildImageAsync_Cancelled_StopsTheBuildInTheEngine()
    {
        // Arrange
        var name = TestRun.UniqueName("build");
        using var context = new BuildContext { ["Dockerfile"] = "FROM alpine\nRUN sleep 300\n" };
        using var cancellation = new CancellationTokenSource();
        var build = docker.Engine.BuildImageAsync(
            new ImageBuildOptions { Tag = name, ContextPath = context.DirectoryPath, Arguments = { ["BUILDKIT_BUILD_NAME"] = name } },
            cancellation.Token);
        await WaitForStatusAsync(name, s => s == "Running");

        // Act
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => build);

        // Assert
        await WaitForStatusAsync(name, s => s != "Running");
        Assert.Empty(await DockerCommand.RunAsync("image", "ls", "--quiet", name));
    }

    private static async Task<Dictionary<string, string>> LabelsAsync(string image) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(
            await DockerCommand.RunAsync("image", "inspect", "--format", "{{json .Config.Labels}}", image))!;

    private static async Task WaitForStatusAsync(string build, Func<string, bool> isExpected)
    {
        var end = DateTime.UtcNow + TimeSpan.FromMinutes(1);
        while (true)
        {
            var builds = await DockerCommand.RunAsync("buildx", "history", "ls", "--format", "{{.Name}}={{.Status}}");
            var status = builds.Split('\n', StringSplitOptions.TrimEntries)
                .FirstOrDefault(b => b.StartsWith($"{build}=", StringComparison.Ordinal))?[(build.Length + 1)..];
            if (status is not null && isExpected(status))
                return;

            Assert.True(DateTime.UtcNow < end, $"The status of the build is still '{status}'.");
            await Task.Delay(100);
        }
    }
}
