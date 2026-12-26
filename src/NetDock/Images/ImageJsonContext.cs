using System.Text.Json.Serialization;

namespace NetDock.Images;

[JsonSerializable(typeof(ImageDescription))]
internal sealed partial class ImageJsonContext : JsonSerializerContext;
