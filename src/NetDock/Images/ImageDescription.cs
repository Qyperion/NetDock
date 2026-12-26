namespace NetDock.Images;

/// <summary>What the engine tells about an image.</summary>
/// <param name="Id">Null if there is no such image.</param>
/// <param name="RepoTags">All its names.</param>
internal sealed record ImageDescription(string? Id, IReadOnlyList<string>? RepoTags);
