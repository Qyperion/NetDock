namespace NetDock.Containers;

/// <summary>What a list tells about a container. The container may belong to somebody else, so there are no methods to change
/// it. <see cref="DockerEngine.GetContainerAsync"/> gives an object that has them.</summary>
/// <param name="Id">The full id.</param>
/// <param name="Name">The name. If Docker could remove the container only in part, it may have none, and this is the
/// id.</param>
/// <param name="Image">The name that the image had when the container was created. If this name now belongs to another image
/// or to none, this is the id of the image.</param>
/// <param name="Status">What the container was doing when the list was made.</param>
public sealed record ContainerSummary(string Id, string Name, string Image, ContainerStatus Status);
