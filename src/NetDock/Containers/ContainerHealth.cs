namespace NetDock.Containers;

/// <summary>What the health check of a container last found.</summary>
public enum ContainerHealth
{
    /// <summary>The container has no health check.</summary>
    None,

    /// <summary>The container is still starting and no check has passed yet.</summary>
    Starting,

    /// <summary>A check has passed. It stays so until as many checks in a row have failed as the health check allows, or until
    /// the container stops or is paused.</summary>
    Healthy,

    /// <summary>As many checks in a row failed as the health check allows, or the container has stopped or is paused.</summary>
    Unhealthy,
}
