using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetDock.Containers;

/// <summary>The body of the request that creates a container, with the names of the Engine API. What is null here is not
/// sent, so the image or the engine decides.</summary>
internal sealed record ContainerCreateBody
{
    public required string Image { get; init; }

    public required IReadOnlyList<string> Env { get; init; }

    /// <summary>Never empty: an empty list would take the entrypoint of the image away.</summary>
    public IReadOnlyList<string>? Entrypoint { get; init; }

    public IReadOnlyList<string>? Cmd { get; init; }

    public string? User { get; init; }

    public string? WorkingDir { get; init; }

    public required IDictionary<string, string> Labels { get; init; }

    /// <summary>The keys are ports such as <c>80/tcp</c>, the values have no meaning.</summary>
    public required IReadOnlyDictionary<string, JsonObject> ExposedPorts { get; init; }

    public required HostSection HostConfig { get; init; }

    public NetworkingSection? NetworkingConfig { get; init; }

    /// <returns>The JSON as it is sent, after <see cref="ContainerOptions.ConfigureRequest"/>.</returns>
    public static JsonObject Write(ContainerOptions options)
    {
        var json = JsonSerializer.SerializeToNode(From(options), ContainerJsonContext.Default.ContainerCreateBody)!.AsObject();
        options.ConfigureRequest?.Invoke(json);
        return json;
    }

    private static ContainerCreateBody From(ContainerOptions options)
    {
        // One port of the container may be open on several ports of the host.
        var ports = options.Ports
            .GroupBy(p => PortKey.Of(p.ContainerPort, p.Protocol), p => new HostPortSection($"{p.HostPort}", p.HostAddress?.ToString()))
            .ToDictionary(p => p.Key, p => p.ToArray());
        return new ContainerCreateBody
        {
            Image = options.Image,
            Env = [.. options.Environment.Select(v => $"{v.Key}={v.Value}")],
            Entrypoint = NullIfEmpty(options.Entrypoint),
            Cmd = NullIfEmpty(options.Command),
            User = options.User,
            WorkingDir = options.WorkingDirectory,
            Labels = options.Labels,
            ExposedPorts = ports.Keys.ToDictionary(k => k, _ => new JsonObject()),
            HostConfig = new HostSection
            {
                NetworkMode = options.Network,
                PortBindings = ports,
                Tmpfs = options.Tmpfs,
                Mounts =
                [
                    .. options.BindMounts.Select(m => new MountSection("bind", ToEnginePath(m.HostPath), m.ContainerPath, m.ReadOnly)),
                    .. options.Volumes.Select(v => new MountSection("volume", v.VolumeName, v.ContainerPath, v.ReadOnly)),
                ],
                Ulimits = options.Ulimits,
            },
            NetworkingConfig = options is { Network: { } network, NetworkAliases: { Count: > 0 } aliases }
                ? new NetworkingSection(new Dictionary<string, EndpointSection> { [network] = new(aliases) })
                : null,
        };
    }

    /// <summary>The path as the engine gets it. One from the root is complete for an engine on Linux, and Windows would put its
    /// current drive before it.</summary>
    internal static string ToEnginePath(string hostPath) => hostPath.StartsWith('/') ? hostPath : Path.GetFullPath(hostPath);

    private static IReadOnlyList<string>? NullIfEmpty(IReadOnlyList<string> values) => values.Count > 0 ? values : null;

    internal sealed record HostSection
    {
        public string? NetworkMode { get; init; }

        public required IReadOnlyDictionary<string, HostPortSection[]> PortBindings { get; init; }

        public required IDictionary<string, string> Tmpfs { get; init; }

        public required IReadOnlyList<MountSection> Mounts { get; init; }

        public required IReadOnlyList<Ulimit> Ulimits { get; init; }
    }

    /// <param name="HostPort">Empty for a port that Docker chooses.</param>
    /// <param name="HostIp">Null for every network interface.</param>
    internal sealed record HostPortSection(string HostPort, string? HostIp);

    internal sealed record MountSection(string Type, string Source, string Target, bool ReadOnly);

    internal sealed record NetworkingSection(IReadOnlyDictionary<string, EndpointSection> EndpointsConfig);

    internal sealed record EndpointSection(IReadOnlyList<string> Aliases);
}
