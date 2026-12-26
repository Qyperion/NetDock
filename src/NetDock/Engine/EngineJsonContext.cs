using System.Text.Json.Serialization;

namespace NetDock.Engine;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(DockerConfiguration))]
[JsonSerializable(typeof(DockerContext))]
[JsonSerializable(typeof(EngineError))]
[JsonSerializable(typeof(EngineVersion))]
internal sealed partial class EngineJsonContext : JsonSerializerContext;
