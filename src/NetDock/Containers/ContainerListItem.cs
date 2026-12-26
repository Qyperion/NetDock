using System.Text.Json;

namespace NetDock.Containers;

/// <summary>A container in the list of the engine.</summary>
internal sealed record ContainerListItem
{
    public required string Id { get; init; }

    /// <summary>Each with a slash before it. Links to the container add names with a second slash, such as <c>/web/db</c>. A
    /// container that was removed only in part may have none.</summary>
    public IReadOnlyList<string>? Names { get; init; }

    public required string Image { get; init; }

    public required ContainerStatus State { get; init; }

    public NetworkSection? NetworkSettings { get; init; }

    public ContainerSummary ToSummary() => new(Id, Names?.FirstOrDefault(n => n.LastIndexOf('/') == 0)?[1..] ?? Id, Image, State);

    /// <param name="Networks">The keys are the names of the networks.</param>
    internal sealed record NetworkSection(IReadOnlyDictionary<string, JsonElement>? Networks);
}
