namespace NetDock.Engine;

/// <summary>The body of an answer with which the engine refuses a request.</summary>
internal sealed record EngineError(string? Message);
