namespace NetDock.Tests.Fakes;

/// <summary>The body of an answer that arrives in pieces: a read never returns more than one of them. What is written goes
/// nowhere, so it can also be a whole connection.</summary>
internal sealed class PieceStream(params byte[][] pieces) : Stream
{
    private readonly TaskCompletionSource _silence = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<byte[]> _pieces = new(pieces);
    private ReadOnlyMemory<byte> _rest;

    /// <summary>Breaks the connection after the last piece, instead of the end of the body.</summary>
    public Exception? Failure { get; init; }

    /// <summary>Sends nothing more after the last piece, but does not end either.</summary>
    public bool StaysOpen { get; init; }

    /// <summary>Ends when somebody waits for more than there is in a body that stays open.</summary>
    public Task Silence => _silence.Task;

    public bool IsDisposed { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_rest.IsEmpty && _pieces.TryDequeue(out var piece))
            _rest = piece;

        if (_rest.IsEmpty && StaysOpen)
        {
            _silence.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (_rest.IsEmpty && Failure is not null)
            throw Failure;

        var count = Math.Min(buffer.Length, _rest.Length);
        _rest[..count].CopyTo(buffer);
        _rest = _rest[count..];
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
    }

    protected override void Dispose(bool disposing) => IsDisposed = true;
}
