using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;
using System.Text.Json.Nodes;

namespace NetDock.Tests.Containers;

public sealed class ContainerRequestTests
{
    private const string Tricky = "two  words \"double\" 'single' back\\slash\\ $HOME `id` %PATH%\r\nдругий рядок 🚢 =x";

    [Fact]
    public async Task CreateContainerAsync_AllOptions_BecomeOneBody()
    {
        // Arrange
        var options = new ContainerOptions
        {
            Image = "redis:alpine",
            Name = "db",
            Environment = { ["MODE"] = "test" },
            Entrypoint = ["redis-server"],
            Command = ["--save", ""],
            Ports =
            [
                new PortBinding(6379),
                new PortBinding(80) { HostPort = 8080 },
                new PortBinding(80) { HostPort = 8081, HostAddress = IPAddress.Loopback },
                new PortBinding(80) { HostPort = 8080, Protocol = PortProtocol.Udp },
            ],
            Network = "tests",
            NetworkAliases = ["cache"],
            Tmpfs = { ["/data"] = "", ["/tmp"] = "size=64m" },
            BindMounts = [new BindMount("/etc/hosts", "/hosts"), new BindMount("/srv", "/srv") { ReadOnly = true }],
            Volumes = [new VolumeMount("orders", "/orders"), new VolumeMount("backup", "/backup") { ReadOnly = true }],
            Ulimits = [new Ulimit("nofile", 1024, 64000)],
            Labels = { ["run"] = "1a" },
            User = "redis",
            WorkingDirectory = "/data",
        };

        // Act
        var body = await GetBodyAsync(options);

        // Assert
        AssertJson(
            """
            {
                "Image": "redis:alpine",
                "Env": ["MODE=test"],
                "Entrypoint": ["redis-server"],
                "Cmd": ["--save", ""],
                "User": "redis",
                "WorkingDir": "/data",
                "Labels": { "run": "1a" },
                "ExposedPorts": { "6379/tcp": {}, "80/tcp": {}, "80/udp": {} },
                "HostConfig": {
                    "NetworkMode": "tests",
                    "PortBindings": {
                        "6379/tcp": [{ "HostPort": "" }],
                        "80/tcp": [{ "HostPort": "8080" }, { "HostPort": "8081", "HostIp": "127.0.0.1" }],
                        "80/udp": [{ "HostPort": "8080" }]
                    },
                    "Tmpfs": { "/data": "", "/tmp": "size=64m" },
                    "Mounts": [
                        { "Type": "bind", "Source": "/etc/hosts", "Target": "/hosts", "ReadOnly": false },
                        { "Type": "bind", "Source": "/srv", "Target": "/srv", "ReadOnly": true },
                        { "Type": "volume", "Source": "orders", "Target": "/orders", "ReadOnly": false },
                        { "Type": "volume", "Source": "backup", "Target": "/backup", "ReadOnly": true }
                    ],
                    "Ulimits": [{ "Name": "nofile", "Soft": 1024, "Hard": 64000 }]
                },
                "NetworkingConfig": { "EndpointsConfig": { "tests": { "Aliases": ["cache"] } } }
            }
            """,
            body);
    }

    [Fact]
    public async Task CreateContainerAsync_OnlyAnImage_LeavesTheRestToTheImageAndDocker()
    {
        // Act
        var body = await GetBodyAsync(new ContainerOptions { Image = "alpine" });

        // Assert
        AssertJson(
            """
            {
                "Image": "alpine",
                "Env": [],
                "Labels": {},
                "ExposedPorts": {},
                "HostConfig": { "PortBindings": {}, "Tmpfs": {}, "Mounts": [], "Ulimits": [] }
            }
            """,
            body);
    }

    [Fact]
    public async Task CreateContainerAsync_ValuesWithSpecialCharacters_StayAsTheyAre()
    {
        // Arrange
        var label = Tricky.Replace("=", "");

        // Act
        var body = await GetBodyAsync(new ContainerOptions
        {
            Image = "alpine",
            Environment = { ["TRICKY"] = Tricky },
            Entrypoint = [Tricky],
            Command = [Tricky, ""],
            Labels = { [label] = Tricky },
            Tmpfs = { [$"/{Tricky}"] = Tricky },
            BindMounts = [new BindMount("/" + Tricky, Tricky)],
        });

        // Assert
        Assert.Equal($"TRICKY={Tricky}", (string?)body["Env"]![0]);
        Assert.Equal(Tricky, (string?)body["Entrypoint"]![0]);
        Assert.Equal([Tricky, ""], body["Cmd"]!.AsArray().Select(a => (string?)a));
        Assert.Equal(Tricky, (string?)body["Labels"]![label]);
        Assert.Equal(Tricky, (string?)body["HostConfig"]!["Tmpfs"]![$"/{Tricky}"]);
        Assert.Equal("/" + Tricky, (string?)body["HostConfig"]!["Mounts"]![0]!["Source"]);
        Assert.Equal(Tricky, (string?)body["HostConfig"]!["Mounts"]![0]!["Target"]);
    }

    [Fact]
    public async Task CreateContainerAsync_ConfigureRequest_ChangesTheFinishedBody()
    {
        // Arrange
        JsonNode? seen = null;

        // Act
        var body = await GetBodyAsync(new ContainerOptions
        {
            Image = "alpine",
            Command = ["true"],
            ConfigureRequest = request =>
            {
                seen = request.DeepClone();
                request["HostConfig"]!["Privileged"] = true;
                request["Volumes"] = new JsonObject { ["/data"] = new JsonObject() };
                request["Cmd"]![0] = "false";
                request.Remove("Env");
            },
        });

        // Assert
        AssertJson(
            """
            {
                "Image": "alpine",
                "Env": [],
                "Cmd": ["true"],
                "Labels": {},
                "ExposedPorts": {},
                "HostConfig": { "PortBindings": {}, "Tmpfs": {}, "Mounts": [], "Ulimits": [] }
            }
            """,
            seen);
        AssertJson(
            """
            {
                "Image": "alpine",
                "Cmd": ["false"],
                "Labels": {},
                "ExposedPorts": {},
                "HostConfig": { "PortBindings": {}, "Tmpfs": {}, "Mounts": [], "Ulimits": [], "Privileged": true },
                "Volumes": { "/data": {} }
            }
            """,
            body);
    }

    private static async Task<JsonNode> GetBodyAsync(ContainerOptions options)
    {
        var handler = new FakeEngineHandler().Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, """{"Id":"c1"}""");
        await using var engine = handler.CreateEngine();
        await engine.CreateContainerAsync(options with { Name = "web" });
        return JsonNode.Parse(Assert.Single(handler.Requests).Body!)!;
    }

    private static void AssertJson(string expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), $"Expected {expected}, but got {actual}");
}
