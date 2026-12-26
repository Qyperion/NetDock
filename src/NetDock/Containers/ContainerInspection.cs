using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace NetDock.Containers;

/// <summary>What the engine knows about a container, as far as this library reads it.</summary>
internal sealed record ContainerInspection
{
    /// <summary>The full id, also when the request named the container in another way.</summary>
    public required string Id { get; init; }

    /// <summary>With a slash before it.</summary>
    public required string Name { get; init; }

    /// <summary>The id of the image that its name led to when the container was created.</summary>
    public string? Image { get; init; }

    public required StateSection State { get; init; }

    public required RequestSection HostConfig { get; init; }

    public ConfigSection? Config { get; init; }

    /// <summary>What is mounted in the container, except for <see cref="RequestSection.Tmpfs"/>.</summary>
    public IReadOnlyList<MountPoint>? Mounts { get; init; }

    public required NetworkSettingsSection NetworkSettings { get; init; }

    /// <summary>The ports such as <c>80/tcp</c> that <see cref="ChosenPorts"/> took out of <see cref="NetworkSettings"/>, because
    /// their host ports may be those of an earlier run.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> UncertainPorts { get; init; } = [];

    /// <summary>The ports that the container publishes, open or not, such as <c>80/tcp</c>. Without a network of its own Docker
    /// ignores what was asked for.</summary>
    public IEnumerable<string> PublishedPorts => HostConfig.NetworkMode is "host" or "none"
        ? []
        : (HostConfig.PortBindings?.Keys ?? [])
            .Union(HostConfig.PublishAllPorts ? Config?.ExposedPorts?.Keys ?? [] : [])
            .Union(NetworkSettings.Ports?.Where(p => p.Value?.Any(o => o.HostPort != "") == true).Select(p => p.Key) ?? [])
            .Union(UncertainPorts);

    /// <summary>Finds where a port of the container is open on the host at the moment.</summary>
    /// <returns>Of several bindings always the same one: that on all addresses of IPv4, or else one on an IPv4 address. Null when
    /// the port is not open, published or not.</returns>
    public OpenPort? FindOpenPort(int containerPort, PortProtocol protocol = PortProtocol.Tcp)
    {
        var open = NetworkSettings.Ports?.GetValueOrDefault(PortKey.Of(containerPort, protocol))?
            .Where(p => p.HostPort != "")
            // Docker Desktop lists them in another order from answer to answer.
            .OrderBy(p => p.HostIp is "" or "0.0.0.0" ? 0 : p.HostIp.Contains(':') ? 2 : 1)
            .ThenBy(p => p.HostPort)
            .ToArray() ?? [];

        // One on all addresses is listed for each family, and old engines may give them different host ports.
        return open is [{ HostIp: "0.0.0.0" } port, ..] && open.Contains(port with { HostIp = "::" })
            ? port with { HostIp = "" }
            : open.FirstOrDefault();
    }

    public bool IsPublished(int containerPort, PortProtocol protocol = PortProtocol.Tcp) =>
        PublishedPorts.Contains(PortKey.Of(containerPort, protocol));

    /// <summary>Whether the container runs and publishes this port. If it is not open all the same, it opens in a moment or
    /// never.</summary>
    public bool ShouldBeOpen(int containerPort, PortProtocol protocol) =>
        State.Status == ContainerStatus.Running && IsPublished(containerPort, protocol);

    /// <summary>How many bindings a port got when the container was created. One on all addresses opens twice, for IPv4 and for
    /// IPv6.</summary>
    public int CountBindings(string portKey) => HostConfig.PortBindings?.GetValueOrDefault(portKey)?.Count ?? 0;

    /// <summary>Tells whether an open host port was given when the container was created, and not left to Docker. A range counts as
    /// given, because Docker takes its ports in turn, so an earlier one soon comes back.</summary>
    public bool IsGiven(string portKey, string hostPort) =>
        HostConfig.PortBindings?.GetValueOrDefault(portKey)?.Any(p => p.HostPort == hostPort || p.HostPort?.Contains('-') == true) == true;

    public ContainerState ToState() => new()
    {
        Status = State.Status,
        StartedAt = NullIfNever(State.StartedAt),
        FinishedAt = NullIfNever(State.FinishedAt),
        ExitCode = State.Status is ContainerStatus.Exited or ContainerStatus.Dead ? State.ExitCode : null,
        Health = State.Health?.Status ?? ContainerHealth.None,
    };

    // The engine writes the first moment of year 1 for what has not happened yet.
    private static DateTimeOffset? NullIfNever(DateTimeOffset time) => time == default ? null : time;

    internal sealed record StateSection
    {
        public required ContainerStatus Status { get; init; }

        public DateTimeOffset StartedAt { get; init; }

        public DateTimeOffset FinishedAt { get; init; }

        /// <summary>Zero as long as the process runs.</summary>
        public int ExitCode { get; init; }

        /// <summary>Whether the kernel killed a process of the last run because the memory was used up.</summary>
        /// <remarks>With containerd before 2.3 the engine may miss it when that was the first process. A restart by a policy clears
        /// it.</remarks>
        public bool OOMKilled { get; init; }

        /// <summary>Null without a health check.</summary>
        public HealthSection? Health { get; init; }
    }

    internal sealed record HealthSection
    {
        /// <summary>What the checks found.</summary>
        public required ContainerHealth Status { get; init; }

        /// <summary>The last few checks, the newest at the end. A new start keeps those of the run before.</summary>
        public IReadOnlyList<HealthCheck>? Log { get; init; }
    }

    internal sealed record HealthCheck
    {
        public required DateTimeOffset Start { get; init; }

        public required int ExitCode { get; init; }

        public required string Output { get; init; }
    }

    /// <summary>What was asked for when the container was created.</summary>
    /// <param name="NetworkMode">The network, <c>host</c> for that of the machine or <c>none</c>.</param>
    /// <param name="PortBindings">The keys are ports of the container, such as <c>80/tcp</c>.</param>
    /// <param name="PublishAllPorts">Whether all <see cref="ConfigSection.ExposedPorts"/> are published too, as with
    /// <c>docker run -P</c>.</param>
    /// <param name="Tmpfs">The keys are paths in the container.</param>
    internal sealed record RequestSection(
        string? NetworkMode,
        IReadOnlyDictionary<string, IReadOnlyList<PublishedPort>?>? PortBindings,
        bool PublishAllPorts = false,
        IReadOnlyDictionary<string, string>? Tmpfs = null);

    /// <param name="Type">For example <c>bind</c>, <c>volume</c> or <c>tmpfs</c>.</param>
    /// <param name="Destination">The path in the container.</param>
    internal sealed record MountPoint(string Type, string Destination);

    /// <summary>The settings of the container together with those of its image.</summary>
    /// <param name="ExposedPorts">The ports such as <c>80/tcp</c> that the image or the container names, without a meaning of their
    /// values.</param>
    /// <param name="Labels">Null without labels.</param>
    internal sealed record ConfigSection(IReadOnlyDictionary<string, JsonObject?>? ExposedPorts, IReadOnlyDictionary<string, string>? Labels = null);

    /// <param name="HostPort">A port or a range. Empty or zero lets Docker choose.</param>
    internal sealed record PublishedPort(string? HostPort);

    /// <param name="Ports">The host ports that are open at the moment, by container port, such as <c>80/tcp</c>. A port that is only
    /// exposed has null, and a container that does not run has none.</param>
    /// <param name="Networks">The networks of the container by their names.</param>
    internal sealed record NetworkSettingsSection(
        IReadOnlyDictionary<string, IReadOnlyList<OpenPort>?>? Ports, IReadOnlyDictionary<string, JoinedNetwork>? Networks = null);

    /// <param name="NetworkID">Empty before the first start.</param>
    internal sealed record JoinedNetwork(string? NetworkID);

    internal sealed record OpenPort
    {
        /// <summary>The address on which it is open. <c>0.0.0.0</c> stands for all of IPv4, <c>::</c> for all of IPv6 and empty for
        /// both.</summary>
        public required string HostIp { get; init; }

        /// <summary>The number. Empty in a network that opens no ports on the host.</summary>
        public required string HostPort { get; init; }
    }
}
