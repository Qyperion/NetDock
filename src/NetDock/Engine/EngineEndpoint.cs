namespace NetDock.Engine;

/// <summary>Where an engine listens and which setting says so.</summary>
/// <param name="Address">A named pipe, a Unix socket or a TCP port.</param>
/// <param name="Source">Ends the sentence "The address comes from …", for example
/// <c>the current Docker context 'desktop-linux'</c>.</param>
/// <param name="Origin">The environment variables that lead the <c>docker</c> command to the same setting, also when they have
/// changed since. Null for an address that is in no setting of the command.</param>
internal sealed record EngineEndpoint(Uri Address, string Source, IReadOnlyList<(string Name, string Value)>? Origin = null)
{
    /// <summary>Null for an engine without TLS.</summary>
    public EngineTls? Tls { get; init; }

    /// <summary>The host on which the engine opens the published ports of containers.</summary>
    public string Host => IsTcp
        ? Address.Host switch
        {
            // These mean every address of a machine. The docker command then connects to this machine; .NET cannot connect to them.
            "0.0.0.0" => "127.0.0.1",
            "[::]" => "[::1]",
            var host => host,
        }
        : "localhost";

    /// <summary>The start of all request addresses. A pipe and a socket have no host, so there it is only a name.</summary>
    public Uri HttpAddress => IsTcp
        ? new Uri($"{(Tls is null ? "http" : "https")}://{Host}:{Address.Port}{Address.AbsolutePath.TrimEnd('/')}/")
        : new Uri("http://docker/");

    public bool IsTcp => Address.Scheme == "tcp";

    /// <summary>Whether this is a pipe, a socket or a loopback address. The name of this machine or its address in a network does
    /// not count.</summary>
    public bool IsOnThisMachine => !IsTcp || HttpAddress.IsLoopback;

    /// <returns>A sentence for messages. It has the address as it was written: the canonical form of a URI loses the dot of
    /// <c>npipe:////./pipe</c>.</returns>
    public override string ToString() => $"The address {Address.OriginalString} comes from {Source}.";
}
