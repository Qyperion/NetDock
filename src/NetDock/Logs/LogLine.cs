namespace NetDock.Logs;

/// <summary>A line of a container's log.</summary>
/// <param name="Source">The stream to which the process wrote it.</param>
/// <param name="Text">The line without its line break.</param>
public sealed record LogLine(LogSource Source, string Text);
