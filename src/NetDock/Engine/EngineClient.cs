using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace NetDock.Engine;

/// <summary>Sends requests to the engine, each of them once. Only a success returns: every other answer and every failure of the
/// connection is a <see cref="DockerException"/>, and a cancellation by the caller an
/// <see cref="OperationCanceledException"/>.</summary>
/// <param name="handler">Carries the requests. The client disposes it.</param>
/// <param name="options">The timeout and the log.</param>
/// <param name="endpoint">Where the requests go. A failure without an answer names it.</param>
internal sealed class EngineClient(HttpMessageHandler handler, DockerEngineOptions options, EngineEndpoint endpoint) : IDisposable
{
    private const int LongestText = 500;

    // The API version of Docker Engine 23, and the one that the requests of this library are written for.
    private static readonly Version OldestApi = new(1, 42);
    private static readonly Version NewestApi = new(1, 44);

    private readonly HttpClient _http = new(handler)
    {
        BaseAddress = endpoint.HttpAddress,
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private readonly CancellationTokenSource _disposal = new();

    private string _apiPath = "";

    /// <summary>Asks the engine for its version and sends all later requests with the newest API version that both sides
    /// know.</summary>
    /// <returns>What the engine tells about itself.</returns>
    /// <exception cref="DockerException">Nothing answers there, or not an engine that knows one of these versions.</exception>
    public async Task<EngineVersion> NegotiateVersionAsync(CancellationToken cancellationToken)
    {
        EngineVersion engine;
        try
        {
            engine = await SendAsync(
                new EngineRequest(HttpMethod.Get, "version", "tell its version"),
                EngineJsonContext.Default.EngineVersion,
                cancellationToken).ConfigureAwait(false);
        }
        catch (DockerException exception) when (exception.StatusCode is not null)
        {
            // It may be another server that listens there.
            throw new DockerException(AddAddress(exception.Message), exception) { StatusCode = exception.StatusCode };
        }

        if (engine.ApiVersion < OldestApi)
            throw new DockerException(AddAddress(
                $"Docker Engine 23 (API version {OldestApi}) or newer is needed, and this is {engine.Version} (API version {engine.ApiVersion})"));

        if (engine.MinApiVersion > NewestApi)
            throw new DockerException(AddAddress(
                $"Docker Engine {engine.Version} needs a newer version of this library: it knows no API version before {engine.MinApiVersion}, "
                + $"and the library none after {NewestApi}"));

        _apiPath = $"v{(engine.ApiVersion < NewestApi ? engine.ApiVersion : NewestApi)}/";
        return engine;
    }

    /// <summary>Sends a request and reads the whole answer within <see cref="DockerEngineOptions.RequestTimeout"/>.</summary>
    /// <returns>The status: 2xx or one of <see cref="EngineRequest.AlsoAccepted"/>.</returns>
    public async Task<HttpStatusCode> SendAsync(EngineRequest request, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        return response.StatusCode;
    }

    /// <summary>Sends a request and reads the whole answer within <see cref="DockerEngineOptions.RequestTimeout"/>.</summary>
    public async Task<T> SendAsync<T>(EngineRequest request, JsonTypeInfo<T> answerType, CancellationToken cancellationToken) =>
        (await SendWithDateAsync(request, answerType, cancellationToken).ConfigureAwait(false)).Answer;

    /// <summary>Sends a request and reads the whole answer within <see cref="DockerEngineOptions.RequestTimeout"/>.</summary>
    /// <returns>The answer and its date by the clock of the engine, cut to whole seconds. The date is null if there is none or if
    /// it cannot be read.</returns>
    public async Task<(T Answer, DateTimeOffset? Date)> SendWithDateAsync<T>(
        EngineRequest request, JsonTypeInfo<T> answerType, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        return (await ReadAsync(request, response, answerType, cancellationToken).ConfigureAwait(false), response.Headers.Date);
    }

    /// <summary>Sends a request and reads the whole answer, for which the engine may take as long as it needs:
    /// <see cref="DockerEngineOptions.RequestTimeout"/> limits only the time until it begins to answer.</summary>
    public async Task<T> OpenAsync<T>(EngineRequest request, JsonTypeInfo<T> answerType, CancellationToken cancellationToken)
    {
        using var response = await OpenAsync(request, cancellationToken).ConfigureAwait(false);
        return await ReadAsync(request, response, answerType, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a request and returns as soon as the engine begins to answer:
    /// <see cref="DockerEngineOptions.RequestTimeout"/> and <paramref name="cancellationToken"/> limit only that. The reading of the
    /// body has tokens of its own.</summary>
    /// <returns>The answer, whose body the caller reads for as long as it takes, and disposes. That closes the connection, also
    /// before the end of the body. When the connection breaks or the client is disposed meanwhile, reading fails with a
    /// <see cref="DockerException"/>.</returns>
    public async Task<HttpResponseMessage> OpenAsync(EngineRequest request, CancellationToken cancellationToken)
    {
        var response = await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        var content = new StreamContent(new OpenedBody(
            await response.Content.ReadAsStreamAsync(CancellationToken.None).ConfigureAwait(false),
            request.Operation,
            _disposal.Token));
        foreach (var (name, values) in response.Content.Headers)
            content.Headers.TryAddWithoutValidation(name, values);

        response.Content = content;
        return response;
    }

    public void Dispose()
    {
        _disposal.Cancel();
        _http.Dispose();
    }

    // Always as UTF-8, as the engine writes it. HttpContent would follow the header of another server, and it fails when that names
    // a character set that .NET does not know.
    private static async Task<T> ReadAsync<T>(
        EngineRequest request, HttpResponseMessage response, JsonTypeInfo<T> answerType, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync(body, answerType, cancellationToken).ConfigureAwait(false)
                ?? throw new JsonException("The answer is null.");
        }
        catch (JsonException exception)
        {
            throw DockerException.FailedTo(request.Operation, $"unexpected answer. {exception.Message}", exception, response.StatusCode);
        }
    }

    private static async Task<string> ReadReasonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        string? message = null;
        try
        {
            message = JsonSerializer.Deserialize(body, EngineJsonContext.Default.EngineError)?.Message;
        }
        catch (JsonException)
        {
            // For example from a proxy. Then the body as it is tells the reason.
        }

        // The whole of it: Docker often writes the cause at the very end.
        if (!string.IsNullOrWhiteSpace(message))
            return message;

        var text = body.Trim();
        return text.Length switch
        {
            0 => $"status {(int)response.StatusCode} without a message.",
            > LongestText => $"{text[..LongestText]}…",
            _ => text,
        };
    }

    private async Task<HttpResponseMessage> SendAsync(EngineRequest request, HttpCompletionOption completion, CancellationToken cancellationToken)
    {
        var limit = TimeLimit.Add(options.RequestTimeout, request.ExtraTime);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        var start = Stopwatch.GetTimestamp();
        // For example a file of an upload cannot be read.
        var outcome = "failed on this machine";
        try
        {
            // Without content .NET sends a request up to three times more when the connection closes before the answer, although the
            // engine may have done by then what it was asked for. Empty content prevents that, and to the engine it is no body.
            var content = request.Content ?? new ByteArrayContent([]);

            // Not disposed: that would dispose the content, and the caller may use the request again.
            var message = new HttpRequestMessage(request.Method, _apiPath + request.Path) { Content = content };
            var response = await _http.SendAsync(message, completion, timeout.Token).ConfigureAwait(false);
            outcome = $"{(int)response.StatusCode}";
            if (response.IsSuccessStatusCode || request.AlsoAccepted.Contains(response.StatusCode))
                return response;

            using (response)
            {
                var reason = await ReadReasonAsync(response, timeout.Token).ConfigureAwait(false);
                throw DockerException.FailedTo(request.Operation, reason, status: response.StatusCode);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            outcome = "cancelled";
            cancellationToken.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested)
            {
                var extra = request.ExtraTime == TimeSpan.Zero ? "" : $" and {request.ExtraTime.InSeconds()} more";
                outcome = $"no answer within {limit.InSeconds()} ({nameof(DockerEngineOptions)}.{nameof(options.RequestTimeout)}{extra}).";
                throw DockerException.FailedTo(request.Operation, AddAddress(outcome), exception);
            }

            outcome = DockerException.ConnectionDisposed;
            throw DockerException.FailedTo(request.Operation, outcome, exception);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            var error = (exception as HttpRequestException)?.HttpRequestError;
            // TlsHandler has explained its failure.
            outcome = error == HttpRequestError.SecureConnectionError ? exception.Message : exception.GetBaseException().Message;
            var hint = error switch
            {
                HttpRequestError.SecureConnectionError => "",
                HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError => " Is Docker running, and may this user connect to it?",
                _ => " The engine may have carried out the request all the same.",
            };
            throw DockerException.FailedTo(request.Operation, AddAddress(outcome) + hint, exception);
        }
        finally
        {
            options.Log?.Invoke($"{request.Method} {request.Path}: {outcome} ({Stopwatch.GetElapsedTime(start).InMilliseconds()})");
        }
    }

    private string AddAddress(string message) => $"{message.TrimEnd('.')}. {endpoint}";
}
