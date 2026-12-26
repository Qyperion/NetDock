namespace NetDock.Containers;

/// <summary>A resource limit of the processes in a container.</summary>
/// <param name="Name">The limit as Docker names it, for example <c>nofile</c> for open files.</param>
/// <param name="Soft">The limit in force, which a process may raise up to <paramref name="Hard"/>.</param>
/// <param name="Hard">The highest value for <paramref name="Soft"/>.</param>
public sealed record Ulimit(string Name, long Soft, long Hard);
