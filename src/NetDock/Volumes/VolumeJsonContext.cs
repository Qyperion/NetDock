using System.Text.Json.Serialization;

namespace NetDock.Volumes;

[JsonSerializable(typeof(VolumeDescription))]
internal sealed partial class VolumeJsonContext : JsonSerializerContext;
