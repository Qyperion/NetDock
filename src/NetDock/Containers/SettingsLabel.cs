using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetDock.Containers;

/// <summary>The label that tells with which settings <see cref="DockerEngine.GetOrCreateContainerAsync"/> has created a container. What the
/// engine says about a container cannot take its place: the settings of the image and the defaults of the engine are in it, too.</summary>
internal static class SettingsLabel
{
    public const string Key = "io.github.qyperion.netdock.settings";

    /// <summary>Adds the label to a request that is complete otherwise.</summary>
    /// <returns>Its value: a hash of every part of the request that an option has changed, so that a difference has a name. The image
    /// is not among them, because its name can lead to another one by now.</returns>
    public static string AddTo(JsonObject request)
    {
        var unchanged = Split(ContainerCreateBody.Write(new ContainerOptions { Image = "any" })).ToDictionary();
        var parts = Split(request)
            .Where(p => !JsonNode.DeepEquals(p.Value, unchanged.GetValueOrDefault(p.Key)))
            .OrderBy(p => p.Key, StringComparer.Ordinal);
        var value = new JsonObject(parts.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)Hash(p.Key, p.Value)))).ToJsonString();
        if (request["Labels"] is not JsonObject labels)
            request["Labels"] = labels = [];

        labels[Key] = value;
        return value;
    }

    /// <param name="label">What the container has. Null if it has no such label.</param>
    /// <param name="wanted">What <see cref="AddTo"/> returned.</param>
    /// <returns>The names of the parts that differ, or null if the label does not come from <see cref="AddTo"/>.</returns>
    public static IReadOnlyList<string>? Compare(string? label, string wanted)
    {
        if (Parse(label) is not { } actual || Parse(wanted) is not { } expected)
            return null;

        return [.. actual.Concat(expected).Select(p => p.Key).Distinct()
            .Where(k => !JsonNode.DeepEquals(actual[k], expected[k])).Order(StringComparer.Ordinal)];
    }

    private static IEnumerable<KeyValuePair<string, JsonNode?>> Split(JsonObject request) => request
        .Where(p => p.Key is not ("Image" or "HostConfig"))
        .Concat((request["HostConfig"] as JsonObject ?? []).Select(p => KeyValuePair.Create($"HostConfig.{p.Key}", p.Value)));

    private static JsonObject? Parse(string? label)
    {
        try
        {
            return label is null ? null : JsonNode.Parse(label) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The order of a dictionary can be another one in every process, and it means nothing to the engine. The environment variables
    // come from a dictionary, too.
    private static string Hash(string part, JsonNode? value)
    {
        var sorted = Sort(value);
        if (part == "Env" && sorted is JsonArray variables)
            sorted = new JsonArray([.. variables.OrderBy(v => v?.ToJsonString(), StringComparer.Ordinal).Select(v => v?.DeepClone())]);

        // Windows finds a path in any case, and after "cd c:\src" a program has its current directory in that spelling.
        if (part == "HostConfig.Mounts" && sorted is JsonArray mounts)
        {
            foreach (var mount in mounts.OfType<JsonObject>())
            {
                if (mount["Source"]?.ToString() is [_, ':', ..] and var path)
                    mount["Source"] = path.ToUpperInvariant();
            }
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sorted?.ToJsonString() ?? "null")))[..16];
    }

    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject fields => new JsonObject(
            fields.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => KeyValuePair.Create(f.Key, Sort(f.Value)))),
        JsonArray items => new JsonArray([.. items.Select(Sort)]),
        _ => node?.DeepClone(),
    };
}
