namespace NetDock.Engine;

/// <summary>The body of an opened answer. Disposing the client ends its reading, although HTTP lets go of an answer as soon as
/// the headers are there. A failure of the connection is a <see cref="DockerException"/>.</summary>
/// <param name="body">The body as HTTP reads it.</param>
/// <param name="operation">See <see cref="EngineRequest.Operation"/>.</param>
/// <param name="disposal">Is cancelled when the client is disposed.</param>
internal sealed class OpenedBody(Stream body, string operation, CancellationToken disposal) : ConnectionStream
{
    public override bool CanWrite => false;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposal);
        try
        {
            return await body.ReadAsync(buffer, either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw DockerException.FailedTo(operation, DockerException.ConnectionDisposed, exception);
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException)
        {
            throw DockerException.FailedTo(operation, exception.Message, exception);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            body.Dispose();

        base.Dispose(disposing);
    }
}
