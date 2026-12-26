namespace NetDock.Containers;

/// <summary>Where a published port of a container accepts connections.</summary>
/// <param name="Host">A name or an address. An IPv6 address is in brackets, as in <see cref="DockerEngine.Host"/>.</param>
/// <param name="Port">The port on this host.</param>
public sealed record HostEndpoint(string Host, int Port)
{
    /// <returns>Host and port, for example <c>localhost:32768</c> or <c>[::1]:32768</c>.</returns>
    public override string ToString() => $"{Host}:{Port}";
}
