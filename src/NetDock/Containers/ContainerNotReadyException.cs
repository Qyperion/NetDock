namespace NetDock.Containers;

/// <summary>A container did not get ready: the time ran out, or it stopped or was never started, which ends the wait at
/// once.</summary>
/// <remarks>The message tells what was awaited and for how long, why the last attempt failed, the state of the container, what
/// its last health check printed and the last lines of its log. A container whose process ends during the wait has stopped, even
/// if a restart policy starts it again.</remarks>
public sealed class ContainerNotReadyException : DockerException
{
    internal ContainerNotReadyException(
        string message, string containerName, bool timedOut = false, int? exitCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        ContainerName = containerName;
        TimedOut = timedOut;
        ExitCode = exitCode;
    }

    /// <summary>The name of the container.</summary>
    public string ContainerName { get; }

    /// <summary>Whether the time ran out. False when the container stopped or was never started.</summary>
    public bool TimedOut { get; }

    /// <summary>The exit code of a container that stopped before or during the wait. Null when the time ran out or the
    /// container was never started.</summary>
    public int? ExitCode { get; }
}
