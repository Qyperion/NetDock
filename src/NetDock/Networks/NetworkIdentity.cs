namespace NetDock.Networks;

/// <summary>A network in the answers of the engine.</summary>
internal sealed record NetworkIdentity
{
    public required string Id { get; init; }

    /// <summary>Null in the answer to a creation.</summary>
    public string? Name { get; init; }
}
