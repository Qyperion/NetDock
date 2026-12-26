namespace NetDock.Containers;

/// <summary>The state of a container at the moment of the call.</summary>
public sealed record ContainerState
{
    /// <summary>What the container is doing.</summary>
    public required ContainerStatus Status { get; init; }

    /// <summary>When it last started, by the clock of the engine. Null before the first start.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When it last stopped, by the clock of the engine; a new start keeps the value. Null before the first
    /// stop.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>The exit code of the process, known only for <see cref="ContainerStatus.Exited"/> and
    /// <see cref="ContainerStatus.Dead"/>. A killed process has 137.</summary>
    public int? ExitCode { get; init; }

    /// <summary>What the health check last found.</summary>
    public ContainerHealth Health { get; init; }
}
