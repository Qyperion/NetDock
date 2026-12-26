namespace NetDock.Files;

/// <summary>What the engine tells about a path in a container.</summary>
internal sealed record PathStat
{
    private const uint DirectoryBit = 1u << 31;

    // A bit for each kind of file but a regular one: directory, link, device, pipe, socket, character device, irregular.
    private const uint KindBits = DirectoryBit | 1 << 27 | 1 << 26 | 1 << 25 | 1 << 24 | 1 << 21 | 1 << 19;

    /// <summary>A directory of which nothing else is known.</summary>
    public static readonly PathStat Directory = new() { Mode = DirectoryBit, LinkTarget = "" };

    /// <summary>The kind and the permissions, with the bits of <c>os.FileMode</c> in Go.</summary>
    public required uint Mode { get; init; }

    /// <summary>Where a link leads in the end, as an absolute path. Empty for everything else.</summary>
    public required string LinkTarget { get; init; }

    public bool IsDirectory => (Mode & DirectoryBit) != 0;

    public bool IsFile => (Mode & KindBits) == 0;
}
