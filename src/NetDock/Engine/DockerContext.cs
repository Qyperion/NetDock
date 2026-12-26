namespace NetDock.Engine;

/// <summary>The <c>meta.json</c> of a Docker context, as far as this library reads it.</summary>
internal sealed record DockerContext(DockerContext.EndpointsSection? Endpoints)
{
    internal sealed record EndpointsSection(EndpointSection? Docker);

    /// <param name="Host">The address. Null stands for the default one.</param>
    /// <param name="SkipTLSVerify">Whether the context uses TLS without checking the certificate of the engine.</param>
    internal sealed record EndpointSection(string? Host, bool SkipTLSVerify);
}
