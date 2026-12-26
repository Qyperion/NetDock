using NetDock.Cli;
using NetDock.Engine;

using System.Net;
using System.Text;

namespace NetDock.Tests.Fakes;

/// <summary>An engine without Docker: records every request and gives the answers that the test set up for its method and
/// path. A request without an answer fails the test.</summary>
internal sealed class FakeEngineHandler : HttpMessageHandler
{
    /// <summary>What messages say about the address when a request gets no answer.</summary>
    public const string Source = $"The address {Address} comes from a test.";

    private const string Address = "unix:///var/run/docker.sock";

    private readonly Lock _sync = new();
    private readonly List<RecordedRequest> _requests = [];
    private readonly Dictionary<string, Queue<Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>>>> _answers = [];

    /// <summary>All requests so far, in the order in which they came.</summary>
    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (_sync)
                return [.. _requests];
        }
    }

    /// <summary>Adds an answer. Several answers for one method and path are given in turn, the last one also to every
    /// further request.</summary>
    /// <param name="path">As in <see cref="RecordedRequest.Path"/>: without the API version and the query.</param>
    public FakeEngineHandler Answer(HttpMethod method, string path, HttpStatusCode status, string? json = null) =>
        Answer(method, path, (_, _) => Task.FromResult(CreateResponse(status, json)));

    /// <inheritdoc cref="Answer(HttpMethod, string, HttpStatusCode, string?)"/>
    /// <param name="answer">Creates the response, for example with a stream, after a delay or by throwing.</param>
    public FakeEngineHandler Answer(HttpMethod method, string path, Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> answer)
    {
        lock (_sync)
        {
            var key = $"{method} {path}";
            if (!_answers.TryGetValue(key, out var answers))
                _answers[key] = answers = [];

            answers.Enqueue(answer);
        }

        return this;
    }

    /// <summary>A response with a JSON body, or without a body.</summary>
    public static HttpResponseMessage CreateResponse(HttpStatusCode status, string? json = null) => new(status)
    {
        Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json"),
    };

    /// <summary>A response whose body the engine sends bit by bit, for example a log.</summary>
    public static HttpResponseMessage CreateResponse(Stream body, string contentType) => new()
    {
        Content = new StreamContent(body) { Headers = { ContentType = new(contentType) } },
    };

    /// <summary>What the engine tells about a container.</summary>
    /// <param name="state">The JSON of its state.</param>
    /// <param name="openPorts">The JSON of its ports that are open on the host.</param>
    /// <param name="publishedPorts">The JSON of the ports that it was created with.</param>
    /// <param name="network">The network that it was created for.</param>
    /// <param name="exposedPorts">The JSON of the ports that it exposes, published or not.</param>
    /// <param name="publishAll">Whether it publishes all of them.</param>
    /// <param name="restartCount">How often its restart policy has started it since somebody else did.</param>
    /// <param name="tmpfs">The JSON of its tmpfs mounts.</param>
    /// <param name="mounts">The JSON of its other mounts.</param>
    public static string Inspection(
        string state = """{"Status":"running"}""",
        string openPorts = "{}",
        string publishedPorts = "{}",
        string network = "bridge",
        string exposedPorts = "null",
        bool publishAll = false,
        int restartCount = 0,
        string tmpfs = "null",
        string mounts = "[]") =>
        $$"""
        {
            "Id": "c1",
            "Name": "/db",
            "State": {{state}},
            "RestartCount": {{restartCount}},
            "Config": { "ExposedPorts": {{exposedPorts}} },
            "HostConfig": {
                "NetworkMode": "{{network}}", "PortBindings": {{publishedPorts}}, "PublishAllPorts": {{(publishAll ? "true" : "false")}},
                "Tmpfs": {{tmpfs}}
            },
            "Mounts": {{mounts}},
            "NetworkSettings": { "Ports": {{openPorts}} }
        }
        """;

    public EngineClient CreateClient(DockerEngineOptions? options = null) => new(this, options ?? new DockerEngineOptions(), CreateEndpoint(Address));

    public DockerEngine CreateEngine(
        DockerEngineOptions? options = null,
        Func<string, CancellationToken, Task>? pullAsync = null,
        string address = Address,
        bool isDockerDesktop = false,
        bool clearsOutOfMemory = true,
        TimeProvider? clock = null,
        TimeSpan? reportTimeout = null)
    {
        options ??= new DockerEngineOptions();
        var endpoint = CreateEndpoint(address);
        return new DockerEngine(CreateClient(options), new DockerCli(options, endpoint), options, endpoint, pullAsync)
        {
            IsDockerDesktop = isDockerDesktop,
            ClearsOutOfMemory = clearsOutOfMemory,
            Clock = clock ?? TimeProvider.System,
            ReportTimeout = reportTimeout ?? TimeSpan.FromSeconds(30),
        };
    }

    private static EngineEndpoint CreateEndpoint(string address) => new(new Uri(address), "a test");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        var body = message.Content is null ? null : await message.Content.ReadAsByteArrayAsync(cancellationToken);
        var request = new RecordedRequest(message.Method, message.RequestUri!, body);
        Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> answer;
        lock (_sync)
        {
            _requests.Add(request);
            if (!_answers.TryGetValue($"{request.Method} {request.Path}", out var answers))
                throw new InvalidOperationException($"The test has no answer for {request}.");

            answer = answers.Count > 1 ? answers.Dequeue() : answers.Peek();
        }

        return await answer(request, cancellationToken);
    }
}
