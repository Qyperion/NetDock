namespace NetDock.Files;

/// <summary>A path in a container after all links on the way were followed.</summary>
/// <param name="Path">The absolute path. Empty for the root.</param>
/// <param name="Stat">What is there. Null if nothing is.</param>
/// <param name="Directory">The path itself if it is a directory, or else the last directory on the way that exists.</param>
internal sealed record ContainerPath(string Path, PathStat? Stat, string Directory);
