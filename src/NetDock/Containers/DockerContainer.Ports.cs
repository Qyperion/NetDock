using System.Net;

namespace NetDock.Containers;

public sealed partial class DockerContainer
{
    private static readonly TimeSpan PortPollInterval = TimeSpan.FromMilliseconds(50);

    // The delay may count from the inspection that shows the end of the run before, which can be the first one here. One second more
    // leaves time for another inspection after it.
    private static readonly TimeSpan PortTimeout = ChosenPorts.LongestDelayOfKnownPort + TimeSpan.FromSeconds(1);

    /// <summary>Tells to which host and port to connect for a published TCP port of the running container.</summary>
    /// <remarks>
    /// <para>Call it after every start: a port that Docker chooses is a new one each time.</para>
    /// <para>The host is <see cref="DockerEngine.Host"/> for a port that is open on all addresses, and the address itself for a port
    /// that is open on a single one. A loopback address in <see cref="PortBinding.HostAddress"/> leads only from the machine of the
    /// engine to the container. If the port has several bindings, this is the one on all addresses of IPv4, or else one on an IPv4
    /// address.</para>
    /// <para>A port that is open on all addresses of IPv4 but not of IPv6, for example with <see cref="IPAddress.Any"/>, has the
    /// host <c>127.0.0.1</c> if the engine is on this machine, because <c>localhost</c> can lead to IPv6 first. The other way round
    /// it is <c>[::1]</c>. With an engine on another machine it is <see cref="DockerEngine.Host"/> in both cases. Before version 27
    /// Docker Engine may choose a different port for each family. Then this is the one of IPv4, and with <c>localhost</c> in place of
    /// the host it could lead to another container.</para>
    /// <para>After a quick restart Docker Desktop goes on naming the old port for a moment, and this method waits for the new one. It
    /// knows the old one if your code waited for the container or asked for a port of it before the restart, over the same connection,
    /// and started it again itself. Otherwise it waits until ten seconds have passed since the end of the run before. On Docker Desktop
    /// it also waits, for about half a minute, when the port does not open at all.</para>
    /// </remarks>
    /// <param name="containerPort">The port in the container, as in <see cref="PortBinding.ContainerPort"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="DockerException">The container does not run or does not publish this port, Docker has not opened it on the
    /// host, as in an internal network, or the engine refused or did not answer. If there is no such port, the message tells the
    /// state of the container and which ports it publishes, and of a container that has stopped also the end of the log.</exception>
    public Task<HostEndpoint> GetHostEndpointAsync(int containerPort, CancellationToken cancellationToken = default) =>
        GetHostEndpointAsync(containerPort, PortProtocol.Tcp, cancellationToken);

    /// <summary>Tells to which host and port to connect for a published port of the running container.</summary>
    /// <param name="containerPort">The port in the container, as in <see cref="PortBinding.ContainerPort"/>.</param>
    /// <param name="protocol">The protocol, as in <see cref="PortBinding.Protocol"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <inheritdoc cref="GetHostEndpointAsync(int, CancellationToken)"/>
    public async Task<HostEndpoint> GetHostEndpointAsync(int containerPort, PortProtocol protocol, CancellationToken cancellationToken = default)
    {
        var start = _engine.Clock.GetTimestamp();
        while (true)
        {
            var inspection = await InspectAsync(cancellationToken).ConfigureAwait(false);
            if (inspection.FindOpenPort(containerPort, protocol) is { } port)
                return GetEndpoint(port);

            // With other engines a port is open as soon as the container runs, or never.
            var mayStillOpen = _engine.IsDockerDesktop && inspection.ShouldBeOpen(containerPort, protocol);
            if (!mayStillOpen || _engine.Clock.GetElapsedTime(start) > PortTimeout)
            {
                var failure = NoHostPort(containerPort, inspection, protocol);
                // This can be the first call that learns that the container has failed after its start.
                throw inspection.State.Status is ContainerStatus.Exited or ContainerStatus.Restarting or ContainerStatus.Dead
                    ? new DockerException(failure.Message + await ReportAsync(wait: null, cancellationToken).ConfigureAwait(false))
                    : failure;
            }

            await Task.Delay(PortPollInterval, _engine.Clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private DockerException NoHostPort(int containerPort, ContainerInspection inspection, PortProtocol protocol = PortProtocol.Tcp)
    {
        var portKey = PortKey.Of(containerPort, protocol);
        var state = inspection.ToState();
        if (inspection.ShouldBeOpen(containerPort, protocol))
            return new DockerException(
                $"Container {_label} is {state.Status} and publishes {portKey}, but "
                + (inspection.UncertainPorts.Contains(portKey)
                    ? "the host port that Docker Desktop names may still be that of the run before."
                    : "Docker has opened no host port for it. An internal network opens none, and neither does Docker Desktop when another "
                    + "container has the port."));

        var status = $"is {state.Status}{(state.ExitCode is { } code ? $" with exit code {code}" : "")}";
        if (inspection.IsPublished(containerPort, protocol))
            return new DockerException(
                $"Container {_label} {(state.StartedAt is null ? "was never started" : status)}, so {portKey} is not open on the host.");

        var published = string.Join(", ", inspection.PublishedPorts);
        return new DockerException(
            $"Container {_label} {status} and has no host port for {portKey}. It publishes {(published == "" ? "no ports" : published)}.");
    }

    private HostEndpoint GetEndpoint(ContainerInspection.OpenPort port)
    {
        var host = port.HostIp switch
        {
            "" => _engine.Host,
            // The name localhost leads to one family first, and perhaps nobody listens there.
            "0.0.0.0" => _engine.Host is "localhost" or "[::1]" ? "127.0.0.1" : _engine.Host,
            "::" => _engine.Endpoint.IsOnThisMachine ? "[::1]" : _engine.Host,
            var address when address.Contains(':') => $"[{address}]",
            var address => address,
        };
        return new HostEndpoint(host, int.Parse(port.HostPort));
    }
}
