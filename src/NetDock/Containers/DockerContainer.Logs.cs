using NetDock.Engine;
using NetDock.Logs;

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace NetDock.Containers;

public sealed partial class DockerContainer
{
    /// <summary>Reads the log line by line, standard output and standard error together, in the order in which the engine
    /// received them.</summary>
    /// <remarks>The request is sent when the enumeration begins, and leaving the loop early closes the
    /// connection.</remarks>
    /// <param name="options">Which part to read. Null reads everything written so far, over all starts, and ends.</param>
    /// <param name="cancellationToken">Ends the reading.</param>
    /// <exception cref="ArgumentException"><see cref="LogOptions.Tail"/> is negative. The call itself throws it, before the
    /// enumeration.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer, or the connection broke: an incomplete log
    /// never looks like a complete one.</exception>
    public IAsyncEnumerable<LogLine> ReadLogsAsync(LogOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new LogOptions();
        // The engine would take it for all lines.
        if (options.Tail is < 0 and var tail)
            throw OptionCheck.Invalid<LogOptions>(nameof(options.Tail), $"has to be zero or more, and not {tail}");

        return ReadLogLinesAsync(options, cancellationToken);
    }

    // Apart from ReadLogsAsync, because an iterator begins to run only when somebody enumerates it.
    private async IAsyncEnumerable<LogLine> ReadLogLinesAsync(
        LogOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var request = new EngineRequest(HttpMethod.Get, $"containers/{Id}/logs?{LogQuery(options)}", $"read the log of container {_label}");
        using var answer = await _engine.Client.OpenAsync(request, cancellationToken).ConfigureAwait(false);
        // A process with a terminal has one raw stream.
        var isMultiplexed = answer.Content.Headers.ContentType?.MediaType != "application/vnd.docker.raw-stream";
        var stream = await answer.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var reader = new OutputReader(stream, isMultiplexed, request.Operation);
        await foreach (var line in reader.ReadLinesAsync(cancellationToken).ConfigureAwait(false))
            yield return line;
    }

    private static string LogQuery(LogOptions options)
    {
        var query = new StringBuilder("stdout=true&stderr=true");
        if (options.Follow)
            query.Append("&follow=true");

        // The fraction is a number of nanoseconds, so its leading zeros count.
        if (options.Since is { } since)
            query.Append(CultureInfo.InvariantCulture, $"&since={since.ToUnixTimeSeconds()}.{since.UtcTicks % TimeSpan.TicksPerSecond * 100:D9}");

        if (options.Tail is { } tail)
            query.Append(CultureInfo.InvariantCulture, $"&tail={tail}");

        return query.ToString();
    }
}
