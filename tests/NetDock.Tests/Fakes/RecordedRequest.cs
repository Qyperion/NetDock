using System.Text;
using System.Text.RegularExpressions;

namespace NetDock.Tests.Fakes;

/// <summary>A request as the engine received it.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Uri">The full address, with the API version.</param>
/// <param name="Bytes">Null or empty for a request without a body.</param>
internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, byte[]? Bytes)
{
    /// <summary>The body as text. Null or empty for a request without one.</summary>
    public string? Body => Bytes is null ? null : Encoding.UTF8.GetString(Bytes);

    /// <summary>The path as in <see cref="NetDock.Engine.EngineRequest.Path"/>, without the API version and without the query.</summary>
    public string Path => Regex.Replace(Uri.AbsolutePath, @"^/(v[\d.]+/)?", "");

    /// <summary>The query with its question mark, or an empty string.</summary>
    public string Query => Uri.Query;

    /// <returns>For example <c>POST containers/c1/stop?t=5</c>.</returns>
    public override string ToString() => $"{Method} {Path}{Query}";
}
