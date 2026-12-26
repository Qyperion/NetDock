namespace NetDock.Containers;

/// <summary>The protocol of a published port. A container may use the same port number for both.</summary>
public enum PortProtocol
{
    /// <summary>TCP, the default of Docker.</summary>
    Tcp,

    /// <summary>UDP.</summary>
    Udp,
}
