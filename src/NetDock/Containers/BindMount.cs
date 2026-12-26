namespace NetDock.Containers;

/// <summary>Mounts a file or directory of the host into a container. The host is the machine of the engine.</summary>
/// <remarks>
/// <para>The engine refuses a <paramref name="HostPath"/> that does not exist
/// (<see cref="System.Net.HttpStatusCode.BadRequest"/>). Only Docker Desktop creates an empty directory for a missing Windows
/// path. To prevent that, the library itself refuses such a path with an <see cref="ArgumentException"/> when the engine is on
/// this machine.</para>
/// <para>A named volume is no bind mount: see <see cref="ContainerOptions.Volumes"/>.</para>
/// </remarks>
/// <param name="HostPath">An existing file or directory. A relative path starts at the current directory. On Windows, a path
/// that begins with a slash leads to a file of the engine itself, for example <c>/var/run/docker.sock</c>.</param>
/// <param name="ContainerPath">The absolute path in the container.</param>
public sealed record BindMount(string HostPath, string ContainerPath)
{
    /// <summary>Whether the container may only read it. By default it may also write, as in Docker.</summary>
    public bool ReadOnly { get; init; }
}
