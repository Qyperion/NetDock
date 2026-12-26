using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace NetDock.Logs;

/// <summary>Joins the pieces of an <see cref="OutputReader"/> into lines. A piece may end anywhere, even inside a character,
/// and the sources take turns, so each source keeps the bytes of its unfinished line.</summary>
internal static class LogLineReader
{
    public static async IAsyncEnumerable<LogLine> ReadLinesAsync(
        this OutputReader reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var output = new ArrayBufferWriter<byte>();
        var error = new ArrayBufferWriter<byte>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false) is (var source, { IsEmpty: false } rest))
        {
            var line = source == LogSource.Error ? error : output;
            while (rest.Span.IndexOf((byte)'\n') is >= 0 and var end)
            {
                line.Write(rest.Span[..end]);
                rest = rest[(end + 1)..];
                yield return Take(source, line);
                cancellationToken.ThrowIfCancellationRequested();
            }

            line.Write(rest.Span);
        }

        if (output.WrittenCount > 0)
            yield return Take(LogSource.Output, output);

        if (error.WrittenCount > 0)
            yield return Take(LogSource.Error, error);
    }

    private static LogLine Take(LogSource source, ArrayBufferWriter<byte> line)
    {
        var bytes = line.WrittenSpan;
        var text = Encoding.UTF8.GetString(bytes is [.. var start, (byte)'\r'] ? start : bytes);
        line.ResetWrittenCount();
        return new LogLine(source, text);
    }
}
