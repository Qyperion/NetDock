using System.Text.Json.Serialization;

namespace NetDock.Compose;

[JsonSerializable(typeof(ImageListItem[]))]
[JsonSerializable(typeof(VolumeList))]
internal sealed partial class ComposeJsonContext : JsonSerializerContext;
