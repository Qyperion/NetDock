using NetDock.Containers;
using NetDock.Logs;

using System.IO.Pipelines;
using System.Net;
using System.Text;

namespace NetDock.Tests.Fakes;

/// <summary>A running container of a fake engine. The test decides what it writes and when it stops.</summary>
internal sealed class FakeContainer
{
    /// <summary>Where the published ports are open. Not localhost, so that a wrong host does not go unnoticed.</summary>
    public const string Host = "127.0.0.2";

    /// <summary>The time of what has not happened yet.</summary>
    public const string Never = "0001-01-01T00:00:00Z";

    private readonly TaskCompletionSource<string> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Pipe> _logs = [new()];
    private readonly Pipe _watch = new();
    private int _followed;
    private int _exitCode;
    private ExecuteResult _executed = new(0, "", "");

    /// <param name="options">Null for the defaults.</param>
    /// <param name="isDockerDesktop">Whether the engine belongs to Docker Desktop, which can name the ports of an earlier
    /// run.</param>
    /// <param name="clearsOutOfMemory">Whether <see cref="IsOutOfMemory"/> is about the last run. In Docker Engine 23 it can be about
    /// the one before.</param>
    /// <param name="reportTimeout">Null for the default.</param>
    public FakeContainer(
        DockerEngineOptions? options = null, bool isDockerDesktop = false, bool clearsOutOfMemory = true, TimeSpan? reportTimeout = null)
    {
        var engine = Engine.CreateEngine(
            options,
            address: $"tcp://{Host}:2375",
            isDockerDesktop: isDockerDesktop,
            clearsOutOfMemory: clearsOutOfMemory,
            reportTimeout: reportTimeout);
        Container = new DockerContainer(engine, "c1", "db");
        Inspect = _ => Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.OK, Inspection()));
        ReadEnd = _ => Task.FromResult(LogAnswer(new PieceStream([.. LogEnd.Select(l => Frame.Output($"{l}\n"))])));
        Engine
            .Answer(HttpMethod.Get, "containers/c1/json", (_, cancellationToken) => Inspect(cancellationToken))
            .Answer(HttpMethod.Post, "containers/c1/wait", (_, _) => Task.FromResult(WatchAnswer()))
            .Answer(HttpMethod.Get, "containers/c1/logs", (request, cancellationToken) => LogRefusal is { } status
                ? Task.FromResult(FakeEngineHandler.CreateResponse(status, """{"message":"no log"}"""))
                : request.Query.Contains("follow=true")
                    ? Task.FromResult(LogAnswer(_logs[_followed++].Reader.AsStream()))
                    : ReadEnd(cancellationToken))
            .Answer(HttpMethod.Post, "containers/c1/exec", (_, _) => Task.FromResult(ExecAnswer()))
            .Answer(HttpMethod.Post, "exec/e1/start", (_, _) => Task.FromResult(
                LogAnswer(new PieceStream(Frame.Output(_executed.Output), Frame.Error(_executed.Error)))))
            .Answer(HttpMethod.Get, "exec/e1/json", (_, _) => Task.FromResult(
                FakeEngineHandler.CreateResponse(HttpStatusCode.OK, $$"""{"Running":false,"ExitCode":{{_executed.ExitCode}}}""")));
    }

    public FakeEngineHandler Engine { get; } = new();

    public DockerContainer Container { get; }

    public string Status { get; set; } = "running";

    public string StartedAt { get; set; } = "2026-05-01T10:00:02.123456789Z";

    /// <summary>When it last stopped, normally a second before its last start.</summary>
    public string FinishedAt { get; set; } = "2026-05-01T10:00:01.123456789Z";

    /// <summary>Whether the kernel has killed a process of the container for lack of memory.</summary>
    public bool IsOutOfMemory { get; set; }

    /// <summary>Null for a container without a health check.</summary>
    public string? Health { get; set; }

    /// <summary>The JSON of the last health checks.</summary>
    public string HealthLog { get; set; } = "[]";

    /// <summary>The host port of port 80. By default nothing listens there; null when the port is not published.</summary>
    public int? HostPort { get; set; } = 1;

    /// <summary>The address of the host on which the port is open, as the engine writes it.</summary>
    public string HostIp { get; set; } = "0.0.0.0";

    /// <summary>Whether the engine names the published port. It does not between two runs, while the container is paused and
    /// for a moment after a start.</summary>
    public bool IsPortOpen { get; set; } = true;

    /// <summary>What a request for the last lines of the log finds.</summary>
    public string[] LogEnd { get; set; } = [];

    /// <summary>The status with which the engine refuses the log. Null when it does not.</summary>
    public HttpStatusCode? LogRefusal { get; set; }

    /// <summary>What a command in the container does. By default it succeeds and prints nothing.</summary>
    public Func<ExecuteResult> Execute { get; set; } = () => new ExecuteResult(0, "", "");

    /// <summary>The status with which the engine refuses a command. Null when it does not.</summary>
    public HttpStatusCode? ExecRefusal { get; set; }

    public Func<CancellationToken, Task<HttpResponseMessage>> Inspect { get; set; }

    public Func<CancellationToken, Task<HttpResponseMessage>> ReadEnd { get; set; }

    public static Task<HttpResponseMessage> RefuseAsync(string message) =>
        Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.InternalServerError, $$"""{"message":"{{message}}"}"""));

    public static async Task<HttpResponseMessage> StaySilentAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new InvalidOperationException("Never reached.");
    }

    public void NeverStart()
    {
        Status = "created";
        StartedAt = Never;
        FinishedAt = Never;
    }

    /// <summary>Writes to the log that a wait follows.</summary>
    public async Task WriteAsync(string text, LogSource source = LogSource.Output) =>
        await _logs[^1].Writer.WriteAsync(source == LogSource.Error ? Frame.Error(text) : Frame.Output(text));

    public void BreakLog(Exception exception) => _logs[^1].Writer.Complete(exception);

    /// <summary>Stops the container. The rest of its log may still be on the way until <see cref="EndLog"/>.</summary>
    public void Exit(int exitCode)
    {
        Status = "exited";
        IsPortOpen = false;
        FinishedAt = "2026-05-01T10:00:03Z";
        _exitCode = exitCode;
        EndWatch($$"""{"StatusCode":{{exitCode}}}""");
    }

    /// <summary>Ends the log that a wait follows. The next request to follow it gets what is written from now on.</summary>
    public void EndLog()
    {
        var ended = _logs[^1];
        // First, because the wait may ask for it at once.
        _logs.Add(new Pipe());
        ended.Writer.Complete();
    }

    /// <summary>Answers the request that waits for the container to stop.</summary>
    public void EndWatch(string answer) => _exit.TrySetResult(answer);

    /// <summary>Whether the wait has closed the connection on which it followed the log.</summary>
    public async Task<bool> IsLogClosedAsync() => (await _logs[^1].Writer.WriteAsync(new byte[1])).IsCompleted;

    /// <summary>Whether the wait has closed the connection on which it watched the container.</summary>
    public async Task<bool> IsWatchClosedAsync() => (await _watch.Writer.WriteAsync(new byte[1])).IsCompleted;

    private string Inspection()
    {
        // Before the status, because Exit changes them the other way round: a running container would have no open port.
        var openPorts = HostPort is null || !IsPortOpen ? "{}" : $$"""{"80/tcp":[{"HostIp":"{{HostIp}}","HostPort":"{{HostPort}}"}]}""";
        var outOfMemory = IsOutOfMemory ? "true" : "false";
        var health = Health is null ? "" : $$""","Health":{"Status":"{{Health}}","Log":{{HealthLog}} }""";
        return FakeEngineHandler.Inspection(
            $$"""{"Status":"{{Status}}","ExitCode":{{_exitCode}},"OOMKilled":{{outOfMemory}},"StartedAt":"{{StartedAt}}","FinishedAt":"{{FinishedAt}}"{{health}} }""",
            openPorts,
            HostPort is null ? "{}" : """{"80/tcp":[{"HostIp":"","HostPort":""}]}""");
    }

    private HttpResponseMessage ExecAnswer()
    {
        if (ExecRefusal is { } status)
            return FakeEngineHandler.CreateResponse(status, """{"message":"no command"}""");

        _executed = Execute();
        return FakeEngineHandler.CreateResponse(HttpStatusCode.Created, """{"Id":"e1"}""");
    }

    private HttpResponseMessage WatchAnswer()
    {
        _ = AnswerAsync();
        return FakeEngineHandler.CreateResponse(_watch.Reader.AsStream(), "application/json");

        async Task AnswerAsync()
        {
            await _watch.Writer.WriteAsync(Encoding.UTF8.GetBytes(await _exit.Task));
            await _watch.Writer.CompleteAsync();
        }
    }

    private static HttpResponseMessage LogAnswer(Stream body) =>
        FakeEngineHandler.CreateResponse(body, "application/vnd.docker.multiplexed-stream");
}
