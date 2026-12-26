namespace NetDock.Logs;

/// <summary>The stream to which a process wrote a line.</summary>
public enum LogSource
{
    /// <summary>Standard output. A container with a terminal has only this one.</summary>
    Output,

    /// <summary>Standard error.</summary>
    Error,
}
