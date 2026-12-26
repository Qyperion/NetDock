namespace NetDock.Engine;

/// <summary>Sends uploads over connections of their own. One handler for all could not keep them apart: a connection that .NET is
/// opening for a request goes to the next one when that request is cancelled, whatever the next one is.</summary>
/// <param name="uploads">For every <c>PUT</c>. This handler disposes both.</param>
/// <param name="others">For all other requests.</param>
internal sealed class SeparateUploads(HttpMessageHandler uploads, HttpMessageHandler others) : DelegatingHandler(others)
{
    private readonly HttpMessageInvoker _uploads = new(uploads);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        request.Method == HttpMethod.Put ? _uploads.SendAsync(request, cancellationToken) : base.SendAsync(request, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _uploads.Dispose();

        base.Dispose(disposing);
    }
}
