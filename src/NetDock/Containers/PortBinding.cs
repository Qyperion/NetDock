using System.Net;

namespace NetDock.Containers;

/// <summary>Publishes a port of a container on the host, by default also for other machines.</summary>
/// <param name="ContainerPort">The port on which the process in the container listens.</param>
public sealed record PortBinding(int ContainerPort)
{
    /// <summary>The protocol, by default TCP. A port that the container uses for both needs a binding for each.</summary>
    public PortProtocol Protocol { get; init; }

    /// <summary>The port on the host. Null lets Docker choose a free one at every start, and
    /// <see cref="DockerContainer.GetHostEndpointAsync(int, CancellationToken)"/> tells which.</summary>
    /// <remarks>The start fails when another container was given the same port. Docker Desktop does not notice every other user of
    /// the port: when a Windows program has it, or a container for which Docker chose it, the start may succeed. Connections
    /// can then reach that other one, or no port is open for this container.</remarks>
    public int? HostPort { get; init; }

    /// <summary>The address of the host on which the port is open. Null opens it on every network interface, so other machines can
    /// connect. <see cref="IPAddress.Any"/> does that only for IPv4, <see cref="IPAddress.IPv6Any"/> only for IPv6. With
    /// <see cref="IPAddress.Loopback"/> only the host itself can connect.</summary>
    /// <remarks>If this is not null, <see cref="DockerEngine.Host"/> may be the wrong address to connect to.
    /// <see cref="DockerContainer.GetHostEndpointAsync(int, CancellationToken)"/> tells the right one. On an IPv6 address an engine
    /// without IPv6 opens no port, although the container starts.</remarks>
    public IPAddress? HostAddress { get; init; }
}
