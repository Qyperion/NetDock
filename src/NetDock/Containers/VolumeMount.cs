namespace NetDock.Containers;

/// <summary>Mounts a named volume into a container.</summary>
/// <remarks>The engine creates a missing volume when it creates the container. That volume stays when the container is removed.
/// <see cref="DockerEngine.CreateVolumeAsync"/> creates one that is removed when you dispose it.</remarks>
/// <param name="VolumeName">The name, for example <see cref="Volumes.DockerVolume.Name"/>.</param>
/// <param name="ContainerPath">The absolute path in the container.</param>
public sealed record VolumeMount(string VolumeName, string ContainerPath)
{
    /// <summary>Whether the container may only read it. By default it may also write, as in Docker.</summary>
    public bool ReadOnly { get; init; }
}
