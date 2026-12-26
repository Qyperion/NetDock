namespace NetDock.Compose;

/// <summary>An image in the list of the engine.</summary>
/// <param name="RepoTags">Its names with their tags. Null, or <c>&lt;none&gt;:&lt;none&gt;</c>, if it has none.</param>
/// <param name="Labels">Null if it has none.</param>
internal sealed record ImageListItem(IReadOnlyList<string>? RepoTags, IReadOnlyDictionary<string, string>? Labels);
