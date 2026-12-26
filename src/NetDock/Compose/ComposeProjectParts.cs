using NetDock.Containers;
using NetDock.Networks;
using NetDock.Volumes;

namespace NetDock.Compose;

/// <summary>What Docker Compose has created for a project and the engine still has.</summary>
/// <param name="Containers">Running or not.</param>
/// <param name="Networks">Without external ones, as with the volumes.</param>
/// <param name="Volumes">The named ones.</param>
/// <param name="Images">The names that Compose gave to what it built.</param>
internal sealed record ComposeProjectParts(
    IReadOnlyList<DockerContainer> Containers,
    IReadOnlyList<DockerNetwork> Networks,
    IReadOnlyList<DockerVolume> Volumes,
    IReadOnlyList<string> Images)
{
    public int Count => Containers.Count + Networks.Count + Volumes.Count + Images.Count;

    // Another start gives the volume that holds the name to itself, so the name of a volume is not enough.
    private IEnumerable<object> Identities =>
        [.. Containers.Select(c => c.Id), .. Networks.Select(n => n.Id), .. Volumes.Select(v => v.Description), .. Images];

    /// <summary>Whether something is here that was not there before.</summary>
    public bool HasMoreThan(ComposeProjectParts before) => Identities.Except(before.Identities).Any();

    /// <returns>For example <c>container 'orders-web-1', network 'orders_default'</c>.</returns>
    public override string ToString() => string.Join(
        ", ",
        [
            .. Containers.Select(c => $"container '{c.Name}'"),
            .. Networks.Select(n => $"network '{n.Name}'"),
            .. Volumes.Select(v => $"volume '{v.Name}'"),
            .. Images.Select(i => $"image '{i}'"),
        ]);
}
