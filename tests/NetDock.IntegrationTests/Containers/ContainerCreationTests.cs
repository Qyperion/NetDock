using NetDock.Containers;
using NetDock.Images;
using NetDock.IntegrationTests.Infrastructure;

using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.IntegrationTests.Containers;

public sealed class ContainerCreationTests(EngineFixture docker)
{
    // Nobody listens on this port, so a pull fails at once and without the internet.
    private const string NoRegistry = "127.0.0.1:1/none:1";
    private const string UnknownId = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task CreateContainerAsync_ValuesWithSpecialCharacters_ArriveExactly()
    {
        // Arrange
        string[] values =
        [
            " two  words ",
            "\"double\" 'single' `id`",
            @"C:\dir\ \\server\share\",
            "$HOME ${HOME} $(id) %PATH% !x",
            "first\nsecond\r\n\tthird\n",
            "Привіт, світе 🚢",
            "=a=b=",
            "",
        ];
        const string script = """printf '<%s>' "$@" "$V0" "$V1" "$V2" "$V3" "$V4" "$V5" "$V6" "$V7" """;
        var options = TestContainer.Options(["sh", "-c", script, "sh", .. values]);
        for (var i = 0; i < values.Length; i++)
        {
            options.Environment[$"V{i}"] = values[i];
            options.Labels[$"label {i}"] = values[i];
        }

        // Act
        await using var container = await docker.Engine.CreateContainerAsync(options);
        await container.StartAsync();

        // Assert
        await DockerCommand.RunAsync("wait", container.Id);
        var log = await DockerCommand.RunAsync("logs", container.Id);
        var labels = JsonNode.Parse(await DockerCommand.RunAsync("inspect", "--format", "{{json .Config.Labels}}", container.Id))!;
        Assert.Equal(string.Concat([.. values.Select(v => $"<{v}>"), .. values.Select(v => $"<{v}>")]), log);
        Assert.Equal(values, values.Select((_, i) => (string?)labels[$"label {i}"]));
    }

    [Fact]
    public async Task CreateContainerAsync_ProcessOptions_TakeEffect()
    {
        // Arrange
        const string script = "id -u; id -g; pwd; stat -c '%u:%g %a' /mem; df -m /mem | awk 'NR == 2 { print $2 }'; ulimit -Sn; ulimit -Hn";
        var options = TestContainer.Options("sh", "-c", script) with
        {
            User = "1000:2000",
            WorkingDirectory = "/srv",
            Tmpfs = new Dictionary<string, string> { ["/mem"] = "uid=10001,gid=5,mode=0700,size=3m" },
            Ulimits = [new Ulimit("nofile", 4096, 8192)],
        };

        // Act
        var output = await TestContainer.RunAsync(docker.Engine, options);

        // Assert
        Assert.Equal(["1000", "2000", "/srv", "10001:5 700", "3", "4096", "8192"], output.Split('\n'));
    }

    [Fact]
    public async Task CreateContainerAsync_EntrypointAndCommand_ReplaceThoseOfTheImage()
    {
        // Arrange
        _ = docker.Engine;
        using var context = new BuildContext
        {
            ["Dockerfile"] = $"""
                FROM alpine
                LABEL {TestRun.Label}
                ENTRYPOINT ["echo", "image"]
                CMD ["default"]
                """,
        };
        var image = TestRun.UniqueName("image");
        await DockerCommand.RunAsync("build", "--quiet", "--tag", image, context.DirectoryPath);
        var options = TestContainer.Options() with { Image = image };

        // Act
        var neither = await TestContainer.RunAsync(docker.Engine, options);
        var command = await TestContainer.RunAsync(docker.Engine, options with { Command = ["given"] });
        var entrypoint = await TestContainer.RunAsync(docker.Engine, options with { Entrypoint = ["echo", "own"] });
        var both = await TestContainer.RunAsync(docker.Engine, options with { Entrypoint = ["echo", "own"], Command = ["given"] });

        // Assert
        Assert.Equal("image default", neither);
        Assert.Equal("image given", command);
        Assert.Equal("own", entrypoint);
        Assert.Equal("own given", both);
    }

    [Fact]
    public async Task CreateContainerAsync_BindMounts_ShowFilesOfTheHost()
    {
        // Arrange
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), TestRun.UniqueName("mount"), "тека з пробілом"));
        try
        {
            var file = Path.Combine(directory.FullName, "realm.json");
            await File.WriteAllTextAsync(file, "from the host");
            var options = TestContainer.Options("sh", "-c", "cat /realm.json; echo x > /realm.json || echo ', read-only'; echo x > /data/written") with
            {
                BindMounts = [new BindMount(file, "/realm.json") { ReadOnly = true }, new BindMount(directory.FullName, "/data")],
            };

            // Act
            var output = await TestContainer.RunAsync(docker.Engine, options);

            // Assert
            Assert.Equal("from the host, read-only", output);
            Assert.Equal("x\n", await File.ReadAllTextAsync(Path.Combine(directory.FullName, "written")));
        }
        finally
        {
            directory.Parent!.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CreateContainerAsync_MissingHostPath_ThrowsWithTheReasonOfTheEngine()
    {
        // Arrange
        var engine = docker.Engine;
        var name = TestRun.UniqueName("container");
        var path = $"/{TestRun.UniqueName("missing")}/realm.json";

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => engine.CreateContainerAsync(TestContainer.Options() with { Name = name, BindMounts = [new BindMount(path, "/realm.json")] }));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(
            $"Docker failed to create container '{name}': invalid mount config for type \"bind\": bind source path does not exist: {path}",
            exception.Message);
        Assert.Empty(await TestContainer.FindByNameAsync(name));
    }

    [Fact(Skip = "Only Docker Desktop on Windows creates missing paths.", SkipType = typeof(Platform), SkipUnless = nameof(Platform.IsWindows))]
    public async Task CreateContainerAsync_MissingWindowsPath_ThrowsAndCreatesNothingOnTheHost()
    {
        // Arrange
        var engine = docker.Engine;
        var name = TestRun.UniqueName("container");
        var directory = Path.Combine(Path.GetTempPath(), TestRun.UniqueName("missing"));
        var path = Path.Combine(directory, "realm.json");
        try
        {
            // Act
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                "options",
                () => engine.CreateContainerAsync(TestContainer.Options() with { Name = name, BindMounts = [new BindMount(path, "/realm.json")] }));

            // Assert
            Assert.Contains($"'{path}'", exception.Message, StringComparison.Ordinal);
            Assert.False(Path.Exists(directory));
            Assert.Empty(await TestContainer.FindByNameAsync(name));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CreateContainerAsync_Ports_AreOpenOnTheGivenPortAndOnOneThatDockerChooses()
    {
        // Arrange: Docker, Linux and Windows choose their ports from other ranges, so nobody gets this one by chance, also not between
        // the two starts.
        var port = Random.Shared.Next(20_000, 30_000);
        var options = TestContainer.Options("sleep", "600") with
        {
            Ports = [new PortBinding(80) { HostPort = port }, new PortBinding(81), new PortBinding(82) { HostAddress = IPAddress.Loopback }],
        };
        await using var container = await docker.Engine.CreateContainerAsync(options);

        for (var start = 0; start < 2; start++)
        {
            // Act
            await container.StartAsync();

            // Assert
            Assert.Equal(port, (await container.GetHostEndpointAsync(80)).Port);
            string[] expected =
            [
                $"80/tcp -> 0.0.0.0:{port}",
                $"81/tcp -> 0.0.0.0:{(await container.GetHostEndpointAsync(81)).Port}",
                $"82/tcp -> 127.0.0.1:{(await container.GetHostEndpointAsync(82)).Port}",
            ];
            // In the second run Docker Desktop first closes the given port and then opens it again.
            await Eventually.IsTrueAsync(
                $"the docker command names {string.Join(", ", expected)} and no other port of IPv4",
                async () => (await DockerCommand.RunAsync("port", container.Id)).Split('\n').Where(l => !l.Contains("[::]")).Order().SequenceEqual(expected));
            await container.KillAsync();
        }
    }

    [Fact]
    public async Task CreateContainerAsync_ConfigureRequest_ReachesFieldsWithoutAnOption()
    {
        // Act
        await using var container = await docker.Engine.CreateContainerAsync(TestContainer.Options("sleep", "600") with
        {
            ConfigureRequest = request =>
            {
                request["HostConfig"]!["Privileged"] = true;
                request["Volumes"] = new JsonObject { ["/data"] = new JsonObject() };
            },
        });

        // Assert
        Assert.Equal("true", await DockerCommand.RunAsync("inspect", "--format", "{{.HostConfig.Privileged}}", container.Id));
        var volume = await TestContainer.GetVolumeAsync(container);
        Assert.Equal(volume, await TestContainer.FindVolumesAsync(volume));
        await container.DisposeAsync();
        Assert.Empty(await TestContainer.FindVolumesAsync(volume));
    }

    [Fact]
    public async Task CreateContainerAsync_NameChosenByDocker_IsTheNameOfTheResult()
    {
        // Act
        await using var container = await docker.Engine.CreateContainerAsync(TestContainer.Options());

        // Assert
        Assert.Equal($"/{container.Name} {container.Id}", await DockerCommand.RunAsync("inspect", "--format", "{{.Name}} {{.Id}}", container.Id));
    }

    [Fact]
    public async Task CreateContainerAsync_MissingImage_IsPulledUnlessThePolicyForbidsIt()
    {
        // Arrange
        var image = $"{TestRun.UniqueName("pulled")}:1";
        var shared = docker.Engine;
        var engine = new DockerEngine(shared.Client, shared.Cli, shared.Options, shared.Endpoint, TagAsync);
        var options = TestContainer.Options("echo", "pulled") with { Image = image };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => engine.CreateContainerAsync(options with { PullPolicy = PullPolicy.Never }));
        try
        {
            var output = await TestContainer.RunAsync(engine, options);

            // Assert
            Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
            Assert.Equal($"Docker failed to create a container of image '{image}': No such image: {image}", exception.Message);
            Assert.Equal("pulled", output);
        }
        finally
        {
            await DockerCommand.RunAsync("rmi", "--force", image);
        }
    }

    [Theory]
    [InlineData(PullPolicy.Missing, NoRegistry, null)]
    [InlineData(PullPolicy.Always, NoRegistry, null)]
    [InlineData(PullPolicy.Never, NoRegistry, HttpStatusCode.NotFound)]
    [InlineData(PullPolicy.Missing, UnknownId, HttpStatusCode.NotFound)]
    [InlineData(PullPolicy.Always, UnknownId, null)]
    [InlineData(PullPolicy.Never, UnknownId, HttpStatusCode.NotFound)]
    public async Task CreateContainerAsync_ImageThatIsNowhere_HasAStatusOnlyIfItIsNotPulled(PullPolicy policy, string image, HttpStatusCode? status)
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => docker.Engine.CreateContainerAsync(TestContainer.Options() with { Image = image, PullPolicy = policy }));

        // Assert
        Assert.Equal(status, exception.StatusCode);
    }

    [Fact]
    public async Task CreateContainerAsync_MissingImageCannotBePulled_ThrowsWithBothReasons()
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => docker.Engine.CreateContainerAsync(TestContainer.Options() with { Image = NoRegistry }));

        // Assert
        Assert.StartsWith(
            $"Docker failed to create a container of image '{NoRegistry}': No such image: {NoRegistry}. "
            + $"Then Docker failed to pull image '{NoRegistry}': exit code 1.\n",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains("connection refused", exception.Message, StringComparison.Ordinal);
    }

    // Gives the wanted name to a real image.
    private static Task TagAsync(string image, CancellationToken cancellationToken) => DockerCommand.TagAsync("alpine", image);
}
