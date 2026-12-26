using NetDock.Volumes;

namespace NetDock.Compose;

/// <summary>The volumes that the engine lists.</summary>
/// <param name="Volumes">Null if there are none.</param>
internal sealed record VolumeList(IReadOnlyList<VolumeDescription>? Volumes);
