using NetDock.IntegrationTests.Infrastructure;

using System.Text.Json.Nodes;

using Request = System.Action<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonNode>;

namespace NetDock.IntegrationTests.Containers;

/// <summary>The table in <c>docs/containers.md</c>: the engine says nothing about a name that it does not know.</summary>
public sealed class ConfigureRequestTests(EngineFixture docker)
{
    private static readonly Dictionary<string, Request> Table = new()
    {
        ["--hostname orders"] = (request, _) => request["Hostname"] = "orders",
        ["--tty --interactive"] = (request, _) => (request["Tty"], request["OpenStdin"]) = (true, true),
        ["--stop-signal SIGINT"] = (request, _) => request["StopSignal"] = "SIGINT",
        ["--add-host db:10.0.0.5"] = (_, host) => host["ExtraHosts"] = new JsonArray("db:10.0.0.5"),
        ["--dns 10.0.0.2"] = (_, host) => host["Dns"] = new JsonArray("10.0.0.2"),
        ["--cpus 1.5"] = (_, host) => host["NanoCpus"] = 1_500_000_000,
        ["--shm-size 1g"] = (_, host) => host["ShmSize"] = 1024 * 1024 * 1024,
        ["--privileged"] = (_, host) => host["Privileged"] = true,
        ["--cap-add CAP_NET_ADMIN"] = (_, host) => host["CapAdd"] = new JsonArray("CAP_NET_ADMIN"),
        ["--init"] = (_, host) => host["Init"] = true,
        ["--read-only"] = (_, host) => host["ReadonlyRootfs"] = true,
        ["--gpus all"] = (_, host) => host["DeviceRequests"] =
            // The command also sends options that nobody has given.
            new JsonArray(new JsonObject { ["Count"] = -1, ["Capabilities"] = new JsonArray(new JsonArray("gpu")), ["Options"] = new JsonObject() }),
    };

    public static TheoryData<string> Options => [.. Table.Keys];

    [Theory]
    [MemberData(nameof(Options))]
    public async Task CreateContainerAsync_ConfigureRequestInPlaceOfAnOption_GivesTheSameContainer(string option)
    {
        // Arrange
        await using var expected = await DockerCommand.CreateContainerAsync(docker.Engine, [.. option.Split(' '), "alpine", "true"]);

        // Act
        await using var container = await docker.Engine.CreateContainerAsync(
            TestContainer.Options("true") with { ConfigureRequest = request => Table[option](request, request["HostConfig"]!) });

        // Assert
        var section = option is "--hostname orders" or "--tty --interactive" or "--stop-signal SIGINT" ? "Config" : "HostConfig";
        foreach (var name in Changes(option))
            Assert.Equal(await ReadAsync(expected.Id, section, name), await ReadAsync(container.Id, section, name));
    }

    // The names that the row of the table sets.
    private static IEnumerable<string> Changes(string option)
    {
        var (request, host) = (new JsonObject(), new JsonObject());
        Table[option](request, host);
        return request.Concat(host).Select(p => p.Key);
    }

    private static Task<string> ReadAsync(string id, string section, string name) =>
        DockerCommand.RunAsync("inspect", "--format", $$$"""{{json .{{{section}}}.{{{name}}}}}""", id);
}
