namespace NetDock.Containers;

/// <summary>What the engine answers when the container that it watches has stopped.</summary>
internal sealed record ContainerExit
{
    /// <summary>The exit code of the process.</summary>
    public required int StatusCode { get; init; }

    /// <summary>Why there is no exit code of a process: the last start failed, or the engine could not watch. Null
    /// otherwise.</summary>
    public ErrorSection? Error { get; init; }

    internal sealed record ErrorSection
    {
        public required string Message { get; init; }
    }
}
