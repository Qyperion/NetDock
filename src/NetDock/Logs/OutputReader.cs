using NetDock.Engine;

using System.Buffers.Binary;
using System.Text;

namespace NetDock.Logs;

/// <summary>Reads what a process wrote, piece by piece. The engine sends the bytes of a process with a terminal as they are.
/// All others come in frames, which keep standard output and standard error apart: one byte for the stream, three zeros, the
/// length as a big-endian number of four bytes, then the bytes of the process.</summary>
/// <remarks>The stream comes from <see cref="EngineClient.OpenAsync(EngineRequest, CancellationToken)"/>, which makes a
/// <see cref="DockerException"/> of a broken connection, and the operation from its request.</remarks>
internal sealed class OutputReader(Stream stream, bool isMultiplexed, string operation)
{
    private const int LongestPiece = 16 * 1024;
    private const int LongestEngineError = 4096;

    private readonly byte[] _buffer = new byte[LongestPiece];
    private readonly byte[] _header = new byte[8];
    private LogSource _source;
    private uint _left;

    /// <summary>Waits for the next bytes of one source.</summary>
    /// <returns>Bytes that stay valid until the next call, and none at the end of the output.</returns>
    /// <exception cref="DockerException">The connection broke, also in the middle of a frame, or the engine reported a
    /// failure in place of the output.</exception>
    public async ValueTask<(LogSource Source, ReadOnlyMemory<byte> Bytes)> ReadAsync(CancellationToken cancellationToken)
    {
        if (!isMultiplexed)
            return (LogSource.Output, _buffer.AsMemory(0, await stream.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false)));

        // A loop, because a frame may be empty.
        while (_left == 0)
            if (!await ReadHeaderAsync(cancellationToken).ConfigureAwait(false))
                return default;

        var count = await stream.ReadAsync(_buffer.AsMemory(0, (int)Math.Min(_left, LongestPiece)), cancellationToken).ConfigureAwait(false);
        if (count == 0)
            throw EndInsideFrame();

        _left -= (uint)count;
        return (_source, _buffer.AsMemory(0, count));
    }

    // Returns false at the end of the output, which is right only between two frames.
    private async Task<bool> ReadHeaderAsync(CancellationToken cancellationToken)
    {
        var count = await stream.ReadAtLeastAsync(_header, _header.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (count == 0)
            return false;

        if (count < _header.Length)
            throw EndInsideFrame();

        _left = BinaryPrimitives.ReadUInt32BigEndian(_header.AsSpan(4));
        _source = _header[0] switch
        {
            // 0 is standard input, which the engine echoes among the output.
            0 or 1 => LogSource.Output,
            2 => LogSource.Error,
            3 => throw Failure(await ReadEngineErrorAsync(cancellationToken).ConfigureAwait(false)),
            var other => throw Failure($"The output has a frame of the unknown stream {other}."),
        };
        return true;
    }

    private async Task<string> ReadEngineErrorAsync(CancellationToken cancellationToken)
    {
        var text = new byte[Math.Min(_left, LongestEngineError)];
        var count = await stream.ReadAtLeastAsync(text, text.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(text, 0, count).Trim();
    }

    private DockerException EndInsideFrame() => Failure("The output ended in the middle of a frame.");

    private DockerException Failure(string reason) => DockerException.FailedTo(operation, reason);
}
