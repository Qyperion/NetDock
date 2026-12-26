namespace NetDock.Engine;

/// <summary>The versions with which an engine introduces itself.</summary>
internal sealed record EngineVersion
{
    /// <summary>The version of Docker Engine, for example <c>29.1.3</c>.</summary>
    public required string Version { get; init; }

    /// <summary>The newest version of the Engine API that it knows.</summary>
    public required Version ApiVersion { get; init; }

    /// <summary>The oldest version of the Engine API that it still answers.</summary>
    public Version? MinApiVersion { get; init; }

    /// <summary>The product that the engine is a part of.</summary>
    public PlatformSection? Platform { get; init; }

    /// <summary>Whether requests go through Docker Desktop, which answers some of them itself.</summary>
    public bool IsDockerDesktop => Platform?.Name?.StartsWith("Docker Desktop", StringComparison.Ordinal) == true;

    /// <param name="Name">For example <c>Docker Desktop 4.103.0 (210443)</c> or <c>Docker Engine - Community</c>.</param>
    internal sealed record PlatformSection(string? Name);
}
