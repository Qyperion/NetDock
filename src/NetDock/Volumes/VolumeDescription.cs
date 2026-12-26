using System.Text.Json.Serialization;

namespace NetDock.Volumes;

/// <summary>A volume in the request that creates it and in the answers of the engine.</summary>
/// <param name="Name">The name, by which alone the engine knows it.</param>
/// <param name="Labels">Null for a volume without labels.</param>
internal sealed record VolumeDescription(string Name, VolumeDescription.LabelsSection? Labels)
{
    /// <param name="Creation">New for every request, so it tells which one created the volume. Null for a volume that the library
    /// did not create.</param>
    /// <param name="ComposeProject">The Compose project to which it belongs. Null for a volume of its own.</param>
    internal sealed record LabelsSection(
        [property: JsonPropertyName("io.github.qyperion.netdock.creation")] string? Creation,
        [property: JsonPropertyName("com.docker.compose.project"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? ComposeProject = null);
}
