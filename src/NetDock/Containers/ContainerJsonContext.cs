using System.Text.Json.Serialization;

namespace NetDock.Containers;

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ContainerCreateBody))]
[JsonSerializable(typeof(ContainerExit))]
[JsonSerializable(typeof(ContainerInspection))]
[JsonSerializable(typeof(ContainerListItem[]))]
[JsonSerializable(typeof(CreatedContainer))]
[JsonSerializable(typeof(Dictionary<string, string[]>))]
[JsonSerializable(typeof(ExecMessages.Command))]
[JsonSerializable(typeof(ExecMessages.Created))]
[JsonSerializable(typeof(ExecMessages.Progress))]
internal sealed partial class ContainerJsonContext : JsonSerializerContext;
