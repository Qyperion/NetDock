namespace NetDock.Containers;

/// <summary>How the engine names a port of a container, for example <c>80/tcp</c>.</summary>
internal static class PortKey
{
    public static string Of(int containerPort, PortProtocol protocol) => $"{containerPort}/{protocol.ToString().ToLowerInvariant()}";
}
