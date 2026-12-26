namespace NetDock.Engine;

/// <summary>HTTP that opens a connection for every request and closes it after the answer.</summary>
internal static class SingleUseConnections
{
    public static SocketsHttpHandler CreateHandler() => new()
    {
        UseProxy = false,
        UseCookies = false,
        // The engine leads a path with an empty id to the list of all objects, which would pass for an answer. And a container that
        // redirects has answered.
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.Zero,
        // .NET keeps no list of connections that it will not use again, unless their number is limited. A request that is
        // cancelled while its connection is being opened then leaves it open until a garbage collection.
        MaxConnectionsPerServer = int.MaxValue - 1,
        PooledConnectionIdleTimeout = TimeSpan.Zero,
        // So the rest of an answer that its reader leaves early is not read either: a followed log would go on for two seconds.
        ResponseDrainTimeout = TimeSpan.Zero,
    };
}
