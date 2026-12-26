namespace NetDock.Containers;

/// <summary>What a container is doing.</summary>
public enum ContainerStatus
{
    /// <summary>Never started.</summary>
    Created,

    /// <summary>Its process runs.</summary>
    Running,

    /// <summary>Its process is suspended.</summary>
    Paused,

    /// <summary>Its process ended, and the restart policy starts it again.</summary>
    Restarting,

    /// <summary>It is being removed.</summary>
    Removing,

    /// <summary>Its process ended or was stopped.</summary>
    Exited,

    /// <summary>It could be removed only in part.</summary>
    Dead,
}
