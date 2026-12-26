using System.Net;

namespace NetDock.Engine;

/// <summary>A request to the engine. The caller may use it again: <see cref="EngineClient"/> sends it once for every call.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">Path and query without the API version and without a slash at the start. The caller escapes the values
/// in it.</param>
/// <param name="Operation">Ends the sentence "Docker failed to …", for example <c>start container 'db'</c>.</param>
internal sealed record EngineRequest(HttpMethod Method, string Path, string Operation)
{
    public HttpContent? Content { get; init; }

    /// <summary>Statuses besides 2xx that are a success of this request.</summary>
    public IReadOnlyCollection<HttpStatusCode> AlsoAccepted { get; init; } = [];

    /// <summary>How long the engine works on this request before it can answer. It is added to
    /// <see cref="DockerEngineOptions.RequestTimeout"/>.</summary>
    public TimeSpan ExtraTime { get; init; }
}
