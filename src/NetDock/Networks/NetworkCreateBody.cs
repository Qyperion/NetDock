namespace NetDock.Networks;

/// <summary>The body of the request that creates a network, with the names of the Engine API.</summary>
internal sealed record NetworkCreateBody(string Name)
{
    /// <summary>Without it, engines before API 1.44 create a second network with the same name.</summary>
    public bool CheckDuplicate => true;
}
