using NetDock.Containers;
using NetDock.Images;
using NetDock.Tests.Fakes;

using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.Tests.Containers;

public sealed class ContainerOptionsTests
{
    // A value for every option and what the engine or the puller has to get because of it, and only because of it.
    internal static readonly Dictionary<string, (object Value, string Sent)> Samples = new()
    {
        [nameof(ContainerOptions.Image)] = ("redis:alpine", """ "Image":"redis:alpine" """),
        [nameof(ContainerOptions.Name)] = ("db", "?name=db"),
        [nameof(ContainerOptions.ReplaceExisting)] = (true, "DELETE containers/c0?force=true&v=true"),
        [nameof(ContainerOptions.PullPolicy)] = (PullPolicy.Always, "pull alpine"),
        [nameof(ContainerOptions.Environment)] = (new Dictionary<string, string> { ["MODE"] = "test", ["EMPTY"] = "" }, """ "Env":["MODE=test","EMPTY="] """),
        [nameof(ContainerOptions.Entrypoint)] = (new[] { "sh", "-c" }, """ "Entrypoint":["sh","-c"] """),
        [nameof(ContainerOptions.Command)] = (new[] { "sleep", "600" }, """ "Cmd":["sleep","600"] """),
        [nameof(ContainerOptions.Ports)] = (new[] { new PortBinding(80) { HostPort = 8080 } }, """ "PortBindings":{"80/tcp":[{"HostPort":"8080"}]} """),
        [nameof(ContainerOptions.Network)] = ("tests", """ "NetworkMode":"tests" """),
        [nameof(ContainerOptions.NetworkAliases)] = (new[] { "sql", "cache" }, """ "EndpointsConfig":{"net":{"Aliases":["sql","cache"]}} """),
        [nameof(ContainerOptions.Tmpfs)] = (new Dictionary<string, string> { ["/data"] = "size=64m" }, """ "Tmpfs":{"/data":"size=64m"} """),
        [nameof(ContainerOptions.BindMounts)] = (
            new[] { new BindMount("/etc/hosts", "/hosts") { ReadOnly = true } },
            """ "Mounts":[{"Type":"bind","Source":"/etc/hosts","Target":"/hosts","ReadOnly":true}] """),
        [nameof(ContainerOptions.Volumes)] = (
            new[] { new VolumeMount("orders", "/data") { ReadOnly = true } },
            """ "Mounts":[{"Type":"volume","Source":"orders","Target":"/data","ReadOnly":true}] """),
        [nameof(ContainerOptions.Ulimits)] = (new[] { new Ulimit("nofile", 1024, 64000) }, """ "Ulimits":[{"Name":"nofile","Soft":1024,"Hard":64000}] """),
        [nameof(ContainerOptions.Labels)] = (new Dictionary<string, string> { ["run"] = "1a" }, """ "Labels":{"run":"1a"} """),
        [nameof(ContainerOptions.User)] = ("1000:1000", """ "User":"1000:1000" """),
        [nameof(ContainerOptions.WorkingDirectory)] = ("/srv", """ "WorkingDir":"/srv" """),
        [nameof(ContainerOptions.ConfigureRequest)] = ((Action<JsonObject>)(r => r["HostConfig"]!["Privileged"] = true), """ "Privileged":true """),
    };

    public static TheoryData<string> All => [.. typeof(ContainerOptions).GetProperties().Select(p => p.Name)];

    public static TheoryData<string, ContainerOptions> Impossible => new()
    {
        { "Image", Alpine with { Image = "" } },
        { "Image", Alpine with { Image = " " } },
        { "Name", Alpine with { Name = "" } },
        { "Name", Alpine with { Name = "a" } },
        { "Name", Alpine with { Name = "/db" } },
        { "Name", Alpine with { Name = "-db" } },
        { "Name", Alpine with { Name = "my db" } },
        { "Name", Alpine with { Name = "db\n" } },
        { "Name", Alpine with { Name = "база" } },
        { "ReplaceExisting", Alpine with { ReplaceExisting = true } },
        { "Entrypoint", Alpine with { Entrypoint = ["sh", null!] } },
        { "Command", Alpine with { Command = [null!, "600"] } },
        { "Ports", Alpine with { Ports = [new(80), new(0)] } },
        { "Ports", Alpine with { Ports = [new(65536)] } },
        { "Ports", Alpine with { Ports = [new(80) { HostPort = 0 }] } },
        { "Ports", Alpine with { Ports = [new(80) { HostPort = 65536 }] } },
        { "Network", Alpine with { Network = "" } },
        { "Network", Alpine with { Network = " " } },
        { "NetworkAliases", Alpine with { NetworkAliases = ["db"] } },
        { "NetworkAliases", Alpine with { NetworkAliases = ["db", null!], Network = "net" } },
        { "Environment", Alpine with { Environment = new Dictionary<string, string> { [""] = "x" } } },
        { "Environment", Alpine with { Environment = new Dictionary<string, string> { ["TOKEN"] = null! } } },
        { "Labels", Alpine with { Labels = new Dictionary<string, string> { [""] = "x" } } },
        { "Labels", Alpine with { Labels = new Dictionary<string, string> { ["run"] = null! } } },
        { "Tmpfs", Alpine with { Tmpfs = new Dictionary<string, string> { [""] = "" } } },
        { "Tmpfs", Alpine with { Tmpfs = new Dictionary<string, string> { ["/data/"] = "" }, Volumes = [new("orders", "/data")] } },
        { "Tmpfs", Alpine with { Tmpfs = new Dictionary<string, string> { ["/data"] = "" }, BindMounts = [new("/etc", "/data/")] } },
        { "BindMounts", Alpine with { BindMounts = [new("", "/data")] } },
        { "BindMounts", Alpine with { BindMounts = [new(" ", "/data")] } },
        { "BindMounts", Alpine with { BindMounts = [new("/etc", null!)] } },
        { "Volumes", Alpine with { Volumes = [new("orders", "/orders"), new("", "/data")] } },
        { "Volumes", Alpine with { Volumes = [new(" ", "/data")] } },
        { "Volumes", Alpine with { Volumes = [new("orders", "")] } },
        { "Volumes", Alpine with { Volumes = [new("/srv/data", "/data")] } },
        { "Volumes", Alpine with { Volumes = [new(@"C:\data", "/data")] } },
        { "User", Alpine with { User = "" } },
        { "WorkingDirectory", Alpine with { WorkingDirectory = " " } },
    };

    private static ContainerOptions Alpine => new() { Image = "alpine" };

    [Theory]
    [MemberData(nameof(All))]
    public async Task CreateContainerAsync_EveryOption_ReachesTheEngine(string option)
    {
        // Arrange
        Assert.True(Samples.TryGetValue(option, out var sample), $"The option {option} has no sample here, so nothing shows that it reaches the engine.");
        var given = Alpine with { Name = "web", Network = "net" };
        var without = await RecordAsync(given);
        typeof(ContainerOptions).GetProperty(option)!.SetValue(given, sample.Value);

        // Act
        var with = await RecordAsync(given);

        // Assert
        Assert.DoesNotContain(sample.Sent.Trim(), without, StringComparison.Ordinal);
        Assert.Contains(sample.Sent.Trim(), with, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Impossible))]
    public async Task CreateContainerAsync_OptionThatCannotWork_ThrowsAndSendsNothing(string option, ContainerOptions options)
    {
        // Arrange
        var handler = new FakeEngineHandler();
        var puller = new FakeImagePuller();
        await using var engine = handler.CreateEngine(pullAsync: puller.PullAsync);

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>(
            "options",
            () => engine.CreateContainerAsync(options with { PullPolicy = PullPolicy.Always }));

        // Assert
        Assert.StartsWith($"ContainerOptions.{option} ", exception.Message, StringComparison.Ordinal);
        Assert.Equal(
            exception.Message,
            (await Assert.ThrowsAsync<ArgumentException>(
                "options", () => engine.GetOrCreateContainerAsync(options with { PullPolicy = PullPolicy.Always }))).Message);
        Assert.Empty(handler.Requests);
        Assert.Empty(puller.Images);
    }

    [Fact]
    public async Task CreateContainerAsync_NameAddedToATemplateThatReplaces_ReplacesTheContainer()
    {
        // Arrange
        var template = Alpine with { ReplaceExisting = true };

        // Act
        var requests = await RecordAsync(template with { Name = "web" });

        // Assert
        Assert.Contains("DELETE containers/c0", requests, StringComparison.Ordinal);
    }

    // Docker ends the key at the first '=', and the rest can be a password that somebody wrote into the wrong place.
    [Theory]
    [InlineData(nameof(ContainerOptions.Environment))]
    [InlineData(nameof(ContainerOptions.Labels))]
    public async Task CreateContainerAsync_KeyWithAnEqualsSign_ThrowsAndNamesOnlyItsBeginning(string option)
    {
        // Arrange
        var handler = new FakeEngineHandler();
        await using var engine = handler.CreateEngine();
        var options = Alpine;
        typeof(ContainerOptions).GetProperty(option)!.SetValue(options, new Dictionary<string, string> { ["SA_PASSWORD=s3cret=1"] = "" });

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => engine.CreateContainerAsync(options));

        // Assert
        Assert.StartsWith(
            $"ContainerOptions.{option} has a key with '=' in it, which begins with 'SA_PASSWORD'.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    // Docker takes both and says nothing, and the files go into memory.
    [Fact]
    public async Task CreateContainerAsync_VolumeAndTmpfsAtOnePath_SaysWhatWouldHappen()
    {
        // Arrange
        await using var engine = new FakeEngineHandler().CreateEngine();
        var options = Alpine with { Tmpfs = new Dictionary<string, string> { ["/data"] = "" }, Volumes = [new("orders", "/data")] };

        // Act
        var exception = await Assert.ThrowsAsync<ArgumentException>("options", () => engine.CreateContainerAsync(options));

        // Assert
        Assert.StartsWith(
            "ContainerOptions.Tmpfs has the path '/data', which a volume or a bind mount has, too. Docker would keep its files in memory.",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ab", 1, 65535)]
    [InlineData("0_My.db-1", 65535, 1)]
    public async Task CreateContainerAsync_UnusualNameAndPorts_AreAccepted(string name, int containerPort, int hostPort)
    {
        // Act
        var requests = await RecordAsync(Alpine with { Name = name, Ports = [new(containerPort) { HostPort = hostPort }] });

        // Assert
        Assert.StartsWith($"POST containers/create?name={name} ", requests, StringComparison.Ordinal);
    }

    // Creates a container on an engine where the name is taken. Returns all requests with their bodies, and the pulls.
    private static async Task<string> RecordAsync(ContainerOptions options)
    {
        var handler = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Conflict)
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1"}""")
            .Answer(HttpMethod.Get, "containers/json", HttpStatusCode.OK, """[{"Id":"c0","Names":["/web"],"Image":"alpine","State":"running"}]""")
            .Answer(HttpMethod.Delete, "containers/c0", HttpStatusCode.NoContent);
        var puller = new FakeImagePuller();
        await using var engine = handler.CreateEngine(pullAsync: puller.PullAsync);
        try
        {
            await engine.CreateContainerAsync(options);
        }
        catch (DockerException exception) when (exception.StatusCode == HttpStatusCode.Conflict && !options.ReplaceExisting)
        {
        }

        return string.Join("\n", [.. handler.Requests.Select(r => $"{r} {r.Body}"), .. puller.Images.Select(i => $"pull {i}")]);
    }
}
