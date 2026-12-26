namespace NetDock.Logs;

/// <summary>Which part of a log <see cref="Containers.DockerContainer.ReadLogsAsync"/> reads. By default everything written
/// so far, over all starts of the container.</summary>
public sealed record LogOptions
{
    /// <summary>Whether reading goes on with new lines until the container stops. Otherwise it ends with the last line
    /// written so far, and so it does when the container does not run.</summary>
    public bool Follow { get; init; }

    /// <summary>Leaves out the lines written before this time, by the clock of the engine.</summary>
    /// <remarks>For the lines since the last start take about 50 milliseconds before
    /// <see cref="Containers.ContainerState.StartedAt"/>, because older engines note the start a little after the first
    /// lines.</remarks>
    public DateTimeOffset? Since { get; init; }

    /// <summary>Starts with this many of the last lines already written, zero or more. Null for all of them.</summary>
    /// <remarks>The engine counts pieces of 16 KB, so a longer line may begin in its middle.</remarks>
    public int? Tail { get; init; }
}
