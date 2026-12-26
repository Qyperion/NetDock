using System.Text.Json.Serialization;

namespace NetDock.Networks;

[JsonSerializable(typeof(NetworkCreateBody))]
[JsonSerializable(typeof(NetworkIdentity[]))]
internal sealed partial class NetworkJsonContext : JsonSerializerContext;
