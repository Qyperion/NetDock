using NetDock.Containers;
using NetDock.Images;
using NetDock.Tests.Fakes;

using System.Collections.Immutable;
using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.Tests.Containers;

public sealed class GetOrCreateContainerTests
{
    private const string Label = "io.github.qyperion.netdock.settings";
    private const string Create = "POST containers/create?name=db";
    private const string List = "list";
    private const string Find = "GET containers/c0/json";
    private const string FindImage = "GET images/redis:alpine/json";
    private const string Remove = "DELETE containers/c0?force=true&v=true";
    private const string Listed = """[{"Id":"c0","Names":["/db"],"Image":"redis:alpine","State":"running"}]""";
    private const string NameTaken = """{"message":"Conflict. The container name \"/db\" is already in use by container \"c0\"."}""";
    private const string NoContainer = """{"message":"No such container: c0"}""";

    private readonly FakeEngineHandler _handler = new();
    private readonly List<string> _log = [];

    private static ContainerOptions Options => new()
    {
        Image = "redis:alpine",
        Name = "db",
        Environment = { ["USER"] = "app", ["PASSWORD"] = "secret" },
        Ports = [new PortBinding(6379)],
    };

    [Fact]
    public async Task GetOrCreateContainerAsync_FreeName_CreatesTheContainer()
    {
        // Arrange
        _handler.Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1"}""");

        // Act
        var container = await CreateEngine().GetOrCreateContainerAsync(Options);

        // Assert
        Assert.Equal(("c1", "db"), (container.Id, container.Name));
        Assert.Equal([Create], Sent());
    }

    // If a new version of the library wrote another label for the same options, it would refuse or replace the containers of everybody
    // who installs it. So a new field has to be null, or what it is without any option, as long as nobody uses it.
    [Fact]
    public async Task GetOrCreateContainerAsync_AllOptions_GiveALabelThatNeverChanges()
    {
        // Act
        var labels = await LabelsOfAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Name = "db",
            ReplaceExisting = true,
            Environment = { ["USER"] = "app", ["PASSWORD"] = "pa ss\"ї" },
            Entrypoint = ["redis-server"],
            Command = ["--save", ""],
            Ports = [new PortBinding(6379), new PortBinding(53) { HostPort = 53, HostAddress = IPAddress.Loopback, Protocol = PortProtocol.Udp }],
            Network = "orders",
            NetworkAliases = ["cache"],
            Tmpfs = { ["/tmp"] = "size=64m" },
            BindMounts = [new BindMount("/etc/hosts", "/hosts") { ReadOnly = true }],
            Volumes = [new VolumeMount("orders", "/data")],
            Ulimits = [new Ulimit("nofile", 1024, 64000)],
            Labels = { ["run"] = "1a" },
            User = "redis",
            WorkingDirectory = "/data",
            ConfigureRequest = request => request["HostConfig"]!["Memory"] = 1024,
        });
        var nothing = await LabelsOfAsync(new ContainerOptions { Image = "redis:alpine", Name = "db" });

        // Assert
        Assert.Equal("1a", (string?)labels["run"]);
        Assert.Equal(JsonNode.Parse(
            """
            {
                "Cmd": "919fb3ef7e05a8f3",
                "Entrypoint": "6c9c436ef8dbe6ea",
                "Env": "0ec1043023fe5c6c",
                "ExposedPorts": "1ba72cd9830d1494",
                "HostConfig.Memory": "e39eef82f61b21e2",
                "HostConfig.Mounts": "ca44a9449fb8309f",
                "HostConfig.NetworkMode": "6b93dcf0ea823702",
                "HostConfig.PortBindings": "9b8fce4ab591cb82",
                "HostConfig.Tmpfs": "96f96f979b77483d",
                "HostConfig.Ulimits": "ab2b6ad74ddb7336",
                "Labels": "bf57bf781e259804",
                "NetworkingConfig": "8424a28237aab46c",
                "User": "840b960bc1e7b590",
                "WorkingDir": "81ce9ab86d722f21"
            }
            """)!.ToJsonString(), (string?)labels[Label]);
        Assert.Equal("{}", (string?)nothing[Label]);
    }

    // After "cd c:\src" a program has its current directory in this spelling, and a relative path begins with it. The value never changes
    // either.
    [Theory]
    [InlineData(@"C:\Src\Orders\scripts")]
    [InlineData(@"c:\src\orders\Scripts")]
    public async Task GetOrCreateContainerAsync_WindowsPathInAnySpelling_GivesTheSameLabel(string path)
    {
        // Act
        var labels = await LabelsOfAsync(new ContainerOptions
        {
            Image = "redis:alpine",
            Name = "db",
            ConfigureRequest = request => request["HostConfig"]!["Mounts"] = new JsonArray(
                new JsonObject { ["Type"] = "bind", ["Source"] = path, ["Target"] = "/scripts", ["ReadOnly"] = false }),
        });

        // Assert
        Assert.Equal("""{"HostConfig.Mounts":"5356f26e0fdf7186"}""", (string?)labels[Label]);
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_RequestLosesItsLabels_StillGetsTheOneOfTheSettings()
    {
        // Act
        var labels = await LabelsOfAsync(Options with { ConfigureRequest = request => request.Remove("Labels") });

        // Assert
        Assert.Equal((string?)(await LabelsOfAsync(Options))[Label], (string?)labels[Label]);
    }

    public static TheoryData<string> Settings => [.. typeof(ContainerOptions).GetProperties().Select(p => p.Name)
        .Except([nameof(ContainerOptions.Image), nameof(ContainerOptions.Name), nameof(ContainerOptions.ReplaceExisting), nameof(ContainerOptions.PullPolicy)])];

    // Only so a new option cannot be forgotten.
    [Theory]
    [MemberData(nameof(Settings))]
    public async Task GetOrCreateContainerAsync_AnyOption_ChangesTheLabel(string option)
    {
        // Arrange
        var given = Options with { Network = "net" };
        var without = await LabelsOfAsync(given);
        typeof(ContainerOptions).GetProperty(option)!.SetValue(given, ContainerOptionsTests.Samples[option].Value);

        // Act
        var with = await LabelsOfAsync(given);

        // Assert
        Assert.NotEqual((string?)without[Label], (string?)with[Label]);
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_CreatedOrFound_StaysWhenTheResultIsDisposed()
    {
        // Arrange
        _handler.Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1"}""");
        AnswerTaken();
        AnswerFind(await ExistingAsync(Options));
        AnswerImage("sha256:1");

        // Act
        await (await CreateEngine().GetOrCreateContainerAsync(Options)).DisposeAsync();
        await (await CreateEngine().GetOrCreateContainerAsync(Options)).DisposeAsync();

        // Assert
        Assert.Equal([Create, Create, List, Find, FindImage], Sent());
    }

    [Theory]
    [InlineData("running")]
    [InlineData("created")]
    [InlineData("exited")]
    [InlineData("paused")]
    public async Task GetOrCreateContainerAsync_SameSettings_ReturnsTheContainerAsItIs(string status)
    {
        // Arrange
        AnswerTaken();
        AnswerFind(await ExistingAsync(Options, status));
        AnswerImage("sha256:1");

        // Act
        var container = await CreateEngine().GetOrCreateContainerAsync(Options with { ReplaceExisting = true });

        // Assert
        Assert.Equal(("c0", "db"), (container.Id, container.Name));
        Assert.Equal([Create, List, Find, FindImage], Sent());
    }

    // An immutable dictionary has another order in every process.
    [Fact]
    public async Task GetOrCreateContainerAsync_AnotherOrder_IsTheSameSetting()
    {
        // Arrange
        AnswerTaken();
        AnswerFind(await ExistingAsync(Options with
        {
            Labels = new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" },
            ConfigureRequest = request => request["HostConfig"]!["Sysctls"] = new JsonObject { ["x"] = "1", ["y"] = "2" },
        }));
        AnswerImage("sha256:1");

        // Act
        var container = await CreateEngine().GetOrCreateContainerAsync(Options with
        {
            Environment = new Dictionary<string, string> { ["PASSWORD"] = "secret", ["USER"] = "app" },
            Labels = new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" },
            ConfigureRequest = request => request["HostConfig"]!["Sysctls"] = new JsonObject { ["y"] = "2", ["x"] = "1" },
        });

        // Assert
        Assert.Equal("c0", container.Id);
    }

    public static TheoryData<string, Func<ContainerOptions, ContainerOptions>> Changes => new()
    {
        { "Env", o => o with { Environment = new Dictionary<string, string>(o.Environment) { ["PASSWORD"] = "another" } } },
        { "Env", o => o with { Environment = new Dictionary<string, string>(o.Environment) { ["NEW"] = "" } } },
        { "Env", o => o with { Environment = new Dictionary<string, string> { ["USER"] = "app" } } },
        { "Env", o => o with { Environment = ImmutableDictionary<string, string>.Empty } },
        { "Entrypoint", o => o with { Entrypoint = ["sh"] } },
        { "Cmd", o => o with { Command = ["--save", ""] } },
        { "ExposedPorts, HostConfig.PortBindings", o => o with { Ports = [new PortBinding(6380)] } },
        { "HostConfig.PortBindings", o => o with { Ports = [new PortBinding(6379) { HostPort = 6379 }] } },
        { "HostConfig.NetworkMode", o => o with { Network = "orders" } },
        { "HostConfig.NetworkMode, NetworkingConfig", o => o with { Network = "orders", NetworkAliases = ["cache"] } },
        { "HostConfig.Tmpfs", o => o with { Tmpfs = new Dictionary<string, string> { ["/data"] = "" } } },
        { "HostConfig.Mounts", o => o with { BindMounts = [new BindMount("/srv", "/srv")] } },
        { "HostConfig.Mounts", o => o with { Volumes = [new VolumeMount("orders", "/data")] } },
        { "HostConfig.Ulimits", o => o with { Ulimits = [new Ulimit("nofile", 1, 2)] } },
        { "Labels", o => o with { Labels = new Dictionary<string, string> { ["run"] = "1" } } },
        { "User", o => o with { User = "redis" } },
        { "WorkingDir", o => o with { WorkingDirectory = "/data" } },
        { "Hostname", o => o with { ConfigureRequest = request => request["Hostname"] = "orders" } },
        { "HostConfig.Memory", o => o with { ConfigureRequest = request => request["HostConfig"]!["Memory"] = 1 } },
        // Without these the container has the entrypoint of its image and the paths that Docker hides.
        { "Entrypoint", o => o with { ConfigureRequest = request => request["Entrypoint"] = new JsonArray() } },
        { "HostConfig.MaskedPaths", o => o with { ConfigureRequest = request => request["HostConfig"]!["MaskedPaths"] = new JsonArray() } },
        { "Env, User", o => o with { Environment = new Dictionary<string, string>(), User = "redis" } },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task GetOrCreateContainerAsync_OtherSettings_ThrowsAndNamesThem(string parts, Func<ContainerOptions, ContainerOptions> change)
    {
        // Arrange
        AnswerTaken();
        AnswerFind(await ExistingAsync(Options));
        AnswerImage("sha256:1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateEngine().GetOrCreateContainerAsync(change(Options)));

        // Assert
        Assert.Equal(Message($"it was created with other settings: {parts}"), exception.Message);
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal([Create, List, Find, FindImage], Sent());
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_NameOfTheImageLeadsToAnotherOne_Throws()
    {
        // Arrange
        AnswerTaken();
        AnswerFind(await ExistingAsync(Options));
        AnswerImage("sha256:2");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateEngine().GetOrCreateContainerAsync(Options));

        // Assert
        Assert.Equal(Message("its image is not the one that 'redis:alpine' is now"), exception.Message);
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_SeveralReasons_AreAllInTheMessage()
    {
        // Arrange
        AnswerTaken();
        AnswerFind(await ExistingAsync(Options));
        AnswerImage("sha256:2");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => CreateEngine().GetOrCreateContainerAsync(Options with { User = "redis" }));

        // Assert
        Assert.Equal(
            Message("it was created with other settings: User, and its image is not the one that 'redis:alpine' is now"), exception.Message);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"com.docker.compose.project":"orders"}""")]
    [InlineData($$"""{"{{Label}}":"not JSON"}""")]
    public async Task GetOrCreateContainerAsync_ContainerOfSomebodyElse_Throws(string labels)
    {
        // Arrange
        AnswerTaken();
        AnswerFind(Existing(labels));
        AnswerImage("sha256:1");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateEngine().GetOrCreateContainerAsync(Options));

        // Assert
        Assert.Equal(Message("it was not created by GetOrCreateContainerAsync, so its settings are unknown"), exception.Message);
    }

    // The engine keeps the id of the network, so not even a new one with the same name helps.
    [Theory]
    [InlineData("exited", HttpStatusCode.NotFound, true)]
    [InlineData("exited", HttpStatusCode.OK, false)]
    [InlineData("running", HttpStatusCode.NotFound, false)]
    public async Task GetOrCreateContainerAsync_NetworkOfAStoppedContainerIsGone_Throws(string status, HttpStatusCode network, bool fails)
    {
        // Arrange
        var options = Options with { Network = "orders" };
        AnswerTaken();
        AnswerFind(await ExistingAsync(options, status, """{"orders":{"NetworkID":"n1"}}"""));
        AnswerImage("sha256:1");
        _handler.Answer(HttpMethod.Get, "networks/n1", network, "{}");

        // Act
        var exception = await Record.ExceptionAsync(() => CreateEngine().GetOrCreateContainerAsync(options));

        // Assert
        Assert.Equal(fails ? Message("its network 'orders' was removed, so it cannot start again") : null, exception?.Message);
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_AnotherNetworkOfAStoppedContainerIsGone_ThrowsWithItsName()
    {
        // Arrange
        var options = Options with { ConfigureRequest = request => request["HostConfig"]!["NetworkMode"] = "orders" };
        AnswerTaken();
        AnswerFind(await ExistingAsync(options, "exited", """{"orders":{"NetworkID":"n1"},"billing":{"NetworkID":"n2"}}"""));
        AnswerImage("sha256:1");
        _handler
            .Answer(HttpMethod.Get, "networks/n1", HttpStatusCode.OK, "{}")
            .Answer(HttpMethod.Get, "networks/n2", HttpStatusCode.NotFound, "{}");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateEngine().GetOrCreateContainerAsync(options));

        // Assert
        Assert.Equal(Message("its network 'billing' was removed, so it cannot start again"), exception.Message);
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_ImageOfConfigureRequest_IsTheOneThatCounts()
    {
        // Arrange
        var options = Options with { Image = "alpine", ConfigureRequest = request => request["Image"] = "redis:alpine" };
        AnswerTaken();
        AnswerFind(await ExistingAsync(options));
        AnswerImage("sha256:1");

        // Act
        var container = await CreateEngine().GetOrCreateContainerAsync(options);

        // Assert
        Assert.Equal("c0", container.Id);
        Assert.Equal([Create, List, Find, FindImage], Sent());
    }

    // The library would not see the parts of such a value.
    [Fact]
    public async Task GetOrCreateContainerAsync_ValuesInPlaceOfNodes_KeepTheirContent()
    {
        // Arrange
        var options = Options with
        {
            ConfigureRequest = request =>
            {
                request["Labels"] = JsonValue.Create(new Dictionary<string, string> { ["run"] = "1a" });
                request["HostConfig"] = JsonValue.Create(new Dictionary<string, bool> { ["Privileged"] = true });
            },
        };

        // Act
        var labels = await LabelsOfAsync(options);

        // Assert
        Assert.Equal("1a", (string?)labels["run"]);
        Assert.Contains("HostConfig.Privileged", (string?)labels[Label], StringComparison.Ordinal);
    }

    // Before its first start a container has no network yet, and the engine makes those of its own anew when it starts.
    [Theory]
    [InlineData("orders", """{"orders":{"NetworkID":""}}""")]
    [InlineData("bridge", """{"bridge":{"NetworkID":"n1"}}""")]
    [InlineData("host", """{"host":{"NetworkID":"n1"}}""")]
    [InlineData("container:c2", "{}")]
    [InlineData(null, """{"bridge":{"NetworkID":"n1"}}""")]
    public async Task GetOrCreateContainerAsync_StoppedContainerWithoutANetworkOfItsOwn_IsReturned(string? network, string networks)
    {
        // Arrange
        var options = Options with { Network = network };
        AnswerTaken();
        AnswerFind(await ExistingAsync(options, "exited", networks));
        AnswerImage("sha256:1");

        // Act
        var container = await CreateEngine().GetOrCreateContainerAsync(options);

        // Assert
        Assert.Equal("c0", container.Id);
        Assert.Equal([Create, List, Find, FindImage], Sent());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOrCreateContainerAsync_ReplaceExistingWithOtherSettings_CreatesANewContainerAndLogsWhy(bool isUnlimited)
    {
        // Arrange
        AnswerTaken();
        _handler
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1","Warnings":["No swap limit"]}""")
            .Answer(HttpMethod.Delete, "containers/c0", HttpStatusCode.NoContent);
        AnswerFind(await ExistingAsync(Options));
        AnswerImage("sha256:1");

        // Act
        var container = await CreateEngine(isUnlimited: isUnlimited)
            .GetOrCreateContainerAsync(Options with { User = "redis", ReplaceExisting = true });

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal([Create, List, Find, FindImage, Remove, Create], Sent());
        Assert.Contains("Container 'db' is replaced: it was created with other settings: User.", _log);
        Assert.Contains("Docker warns about container 'db': No swap limit", _log);
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_SomebodyElseReplacesItAgainAndAgain_ThrowsWhenTheTimeIsUp()
    {
        // Arrange
        AnswerTaken();
        AnswerFind(await ExistingAsync(Options));
        AnswerImage("sha256:1");
        var clock = new FakeClock();
        _handler.Answer(HttpMethod.Delete, "containers/c0", (_, _) =>
        {
            clock.Time += TimeSpan.FromSeconds(1);
            return Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.NoContent));
        });

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => CreateEngine(clock: clock).GetOrCreateContainerAsync(Options with { User = "redis", ReplaceExisting = true }));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal(120, Sent().Count(r => r == Remove));
        Assert.Equal(120, _log.Count(l => l.Contains("is replaced", StringComparison.Ordinal)));
    }

    // The engine gives the name away at once and shows the container only when it is complete.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOrCreateContainerAsync_SomebodyElseIsJustCreatingIt_WaitsForTheContainer(bool isUnlimited)
    {
        // Arrange
        AnswerTaken();
        AnswerList("[]");
        AnswerList("[]");
        AnswerFind(await ExistingAsync(Options));
        AnswerImage("sha256:1");

        // Act
        var container = await CreateEngine(isUnlimited: isUnlimited).GetOrCreateContainerAsync(Options);

        // Assert
        Assert.Equal("c0", container.Id);
        Assert.Equal([Create, List, Create, List, Create, List, Find, FindImage], Sent());
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_SomebodyElseRemovesItMeanwhile_CreatesIt()
    {
        // Arrange
        AnswerTaken();
        AnswerList(Listed);
        _handler
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1"}""")
            .Answer(HttpMethod.Get, "containers/c0/json", HttpStatusCode.NotFound, NoContainer);

        // Act
        var container = await CreateEngine().GetOrCreateContainerAsync(Options);

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal([Create, List, Find, Create], Sent());
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_NameStaysTakenButTheContainerNeverShows_ThrowsWhenTheTimeIsUp()
    {
        // Arrange
        AnswerTaken();
        AnswerList("[]");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => CreateEngine(clock: new FakeClock()).GetOrCreateContainerAsync(Options));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.StartsWith("Docker failed to create container 'db': Conflict. The container name", exception.Message, StringComparison.Ordinal);
        Assert.InRange(_handler.Requests.Count, 1000, 3000);
    }

    // For example a volume of this name that belongs to another driver.
    [Fact]
    public async Task GetOrCreateContainerAsync_ConflictAboutSomethingElse_ThrowsAtOnce()
    {
        // Arrange
        _handler
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Conflict, """{"message":"volume name must be unique"}""");
        AnswerList("[]");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => CreateEngine().GetOrCreateContainerAsync(Options));

        // Assert
        Assert.Equal("Docker failed to create container 'db': volume name must be unique", exception.Message);
        Assert.Equal([Create, List], Sent());
    }

    // The engine also lists names that only contain this one.
    [Fact]
    public async Task GetOrCreateContainerAsync_ContainerWithASimilarName_IsNotTheOne()
    {
        // Arrange
        AnswerTaken();
        _handler.Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1"}""");
        AnswerList(Listed.Replace("/db", "/db-2"));

        // Act
        var container = await CreateEngine().GetOrCreateContainerAsync(Options with { ReplaceExisting = true });

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal([Create, List, Create], Sent());
    }

    // Neither can run again, whoever created it, and the name is free only when it is gone.
    [Theory]
    [InlineData("removing")]
    [InlineData("dead")]
    public async Task GetOrCreateContainerAsync_ContainerOnItsWayOut_RemovesItAndCreatesANewOne(string status)
    {
        // Arrange
        AnswerTaken();
        _handler
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1"}""")
            .Answer(HttpMethod.Delete, "containers/c0", HttpStatusCode.NoContent);
        AnswerFind(Existing("null", status));

        // Act
        var container = await CreateEngine().GetOrCreateContainerAsync(Options);

        // Assert
        Assert.Equal("c1", container.Id);
        Assert.Equal([Create, List, Find, Remove, Create], Sent());
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_AlwaysPull_PullsOnceAndThenLooksForTheContainer()
    {
        // Arrange
        var puller = new FakeImagePuller();
        var options = Options with { PullPolicy = PullPolicy.Always };
        AnswerTaken();
        AnswerFind(await ExistingAsync(Options));
        AnswerImage("sha256:1");

        // Act
        var container = await CreateEngine(puller: puller).GetOrCreateContainerAsync(options);

        // Assert
        Assert.Equal("c0", container.Id);
        Assert.Equal(["redis:alpine"], puller.Images);
    }

    [Fact]
    public async Task GetOrCreateContainerAsync_NoName_ThrowsAndSendsNothing()
    {
        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>(
            "options", () => CreateEngine().GetOrCreateContainerAsync(new ContainerOptions { Image = "redis:alpine" }));

        // Assert
        Assert.StartsWith("ContainerOptions.Name is null, but the name is what finds the container again.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(_handler.Requests);
    }

    private static string Message(string reason) =>
        $"Docker failed to create container 'db': there is one with this name, but {reason}. "
        + "ContainerOptions.ReplaceExisting removes it and its data, except for named volumes, and creates a new one.";

    // As a call with these options has created it.
    private static async Task<string> ExistingAsync(ContainerOptions options, string status = "running", string networks = "{}") =>
        Existing((await LabelsOfAsync(options)).ToJsonString(), status, networks);

    internal static async Task<JsonNode> LabelsOfAsync(ContainerOptions options)
    {
        var handler = new FakeEngineHandler().Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c0"}""");
        await handler.CreateEngine().GetOrCreateContainerAsync(options);
        return JsonNode.Parse(handler.Requests[0].Body!)!["Labels"]!;
    }

    private static string Existing(string labels, string status = "running", string networks = "{}") =>
        $$"""
        {
            "Id": "c0",
            "Name": "/db",
            "Image": "sha256:1",
            "State": { "Status": "{{status}}" },
            "Config": { "Labels": {{labels}} },
            "HostConfig": { "NetworkMode": "bridge" },
            "NetworkSettings": { "Networks": {{networks}} }
        }
        """;

    private void AnswerTaken() => _handler.Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Conflict, NameTaken);

    private void AnswerFind(string inspection)
    {
        AnswerList(Listed);
        _handler.Answer(HttpMethod.Get, "containers/c0/json", HttpStatusCode.OK, inspection);
    }

    private void AnswerList(string containers) => _handler.Answer(HttpMethod.Get, "containers/json", HttpStatusCode.OK, containers);

    private void AnswerImage(string id) =>
        _handler.Answer(HttpMethod.Get, "images/redis:alpine/json", HttpStatusCode.OK, $$"""{"Id":"{{id}}"}""");

    private DockerEngine CreateEngine(FakeImagePuller? puller = null, TimeProvider? clock = null, bool isUnlimited = false)
    {
        var options = new DockerEngineOptions { Log = _log.Add };
        return _handler.CreateEngine(
            isUnlimited ? options with { RequestTimeout = Timeout.InfiniteTimeSpan } : options,
            (puller ?? new FakeImagePuller()).PullAsync,
            clock: clock);
    }

    private IEnumerable<string> Sent() => _handler.Requests.Select(r => r.Path == "containers/json" ? List : r.ToString());
}
