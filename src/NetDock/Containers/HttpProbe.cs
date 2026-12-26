using NetDock.Engine;

using System.Net;
using System.Net.Sockets;

namespace NetDock.Containers;

/// <summary>Asks over HTTP whether the process in a container is ready.</summary>
internal sealed class HttpProbe(Func<HttpStatusCode, bool> isReady, TimeSpan attemptTimeout) : IDisposable
{
    // A new connection for every attempt: one from before the process was ready proves nothing. When the process hangs up without
    // an answer, .NET itself asks again, up to three times, each time on another new connection.
    private readonly HttpClient _http = new(SingleUseConnections.CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Makes one attempt.</summary>
    /// <returns>Null when the process is ready, otherwise why the attempt failed.</returns>
    public async Task<Exception?> TryAsync(Uri address, CancellationToken cancellationToken)
    {
        // HttpClient itself refuses a timeout of more than 24 days.
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(attemptTimeout);
        HttpStatusCode status;
        try
        {
            using var answer = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false);
            status = answer.StatusCode;
        }
        // The second one comes on Linux, if the connection is reset at once.
        catch (Exception exception) when (exception is HttpRequestException or SocketException)
        {
            // The outer message often says only that an error occurred.
            return new HttpRequestException($"{address} failed: {exception.GetBaseException().Message}", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            const string option = $"{nameof(DockerEngineOptions)}.{nameof(DockerEngineOptions.HttpAttemptTimeout)}";
            return new HttpRequestException($"{address} gave no answer within {attemptTimeout.InSeconds()} ({option}).", exception);
        }

        return isReady(status)
            ? null
            : new HttpRequestException($"{address} answered with status {(int)status} ({status}).", inner: null, status);
    }

    public void Dispose() => _http.Dispose();
}
