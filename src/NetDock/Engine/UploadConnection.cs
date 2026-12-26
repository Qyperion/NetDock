using System.IO.Pipelines;

namespace NetDock.Engine;

/// <summary>A connection for a request with a long body. The engine may refuse such a request before it has all of the body: it
/// answers, closes the connection and reads no more. HTTP looks for the answer only after the last byte of the body, so on a
/// named pipe it would wait for ever, and elsewhere its failure to write would hide the reason.</summary>
/// <remarks>This one receives from the beginning, and what is written after the engine has closed it goes nowhere. The first byte
/// of the answer would be too early for that: Docker Desktop sends the end of it only after more of the body.</remarks>
internal sealed class UploadConnection : ConnectionStream
{
    private readonly Stream _connection;
    private readonly Pipe _answer = new();
    private readonly CancellationTokenSource _closed = new();

    public UploadConnection(Stream connection)
    {
        _connection = connection;
        _ = ReceiveAsync();
    }

    public override bool CanWrite => true;

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _answer.Reader.AsStream().ReadAsync(buffer, cancellationToken);

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_closed.IsCancellationRequested)
            return;

        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        try
        {
            await _connection.WriteAsync(buffer, either.Token).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // HTTP reads next, and finds the reason or the end of the connection.
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _connection.Dispose();

        base.Dispose(disposing);
    }

    private async Task ReceiveAsync()
    {
        // A connection that breaks is closed, too: what came before can be the whole answer.
        await _connection.CopyToAsync(_answer.Writer, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await _answer.Writer.CompleteAsync().ConfigureAwait(false);
        await _closed.CancelAsync().ConfigureAwait(false);
    }
}
