using System.Text.Json.Serialization;

namespace NetDock.Files;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PathStat))]
internal sealed partial class FileJsonContext : JsonSerializerContext;
