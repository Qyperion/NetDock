namespace NetDock.Containers;

/// <summary>The answer of the engine to the creation of a container.</summary>
internal sealed record CreatedContainer
{
    public required string Id { get; init; }

    /// <summary>What the engine leaves out although the request asked for it.</summary>
    public IReadOnlyList<string>? Warnings { get; init; }
}
