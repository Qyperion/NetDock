namespace NetDock.Engine;

/// <summary>The <c>config.json</c> of the <c>docker</c> command, as far as this library reads it.</summary>
/// <param name="CurrentContext">Null when nobody selected a context.</param>
internal sealed record DockerConfiguration(string? CurrentContext);
