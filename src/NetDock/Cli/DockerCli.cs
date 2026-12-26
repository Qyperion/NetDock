using NetDock.Engine;

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace NetDock.Cli;

/// <summary>The <c>docker</c> command, for what it does and the Engine API does not: BuildKit builds, <c>.dockerignore</c>, the
/// registry logins of the user and Compose files.</summary>
/// <param name="options">The log to write.</param>
/// <param name="endpoint">The engine to use. By now the settings of the command may lead to another one.</param>
/// <param name="program">The full path of a program that tests put in its place. Null finds the command in <c>PATH</c>.</param>
internal sealed class DockerCli(DockerEngineOptions options, EngineEndpoint endpoint, string? program = null) : IAsyncDisposable
{
    private const int ReportedLines = 100;
    private const string BuildKitVariable = "DOCKER_BUILDKIT";
    private const string BuilderVariable = "BUILDX_BUILDER";

    // They choose the engine, or turn on TLS, for which the command then looks for certificates.
    private static readonly string[] EngineVariables =
        ["DOCKER_HOST", "DOCKER_CONTEXT", "DOCKER_TLS", "DOCKER_TLS_VERIFY", "DOCKER_CERT_PATH"];

    private readonly CancellationTokenSource _disposal = new();
    private readonly Lock _sync = new();
    private readonly List<Call> _calls = [];

    /// <summary>The environment variables that this class sets or removes for the command, so no secret can have such a
    /// name.</summary>
    public static IReadOnlyList<string> OwnVariables { get; } = [.. EngineVariables, BuildKitVariable, BuilderVariable];

    /// <summary>How long the output may stay open after the end of the command. A process that it left behind can keep it open for
    /// ever.</summary>
    public TimeSpan OutputTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Runs the command until it ends. Cancelling kills it together with the processes that it started.</summary>
    /// <param name="operation">See <see cref="EngineRequest.Operation"/>, for example <c>pull image 'redis'</c>.</param>
    /// <param name="arguments">The arguments as the command receives them, without quotes.</param>
    /// <param name="secrets">Environment variables of the command whose values stay out of exceptions and of
    /// <see cref="DockerEngineOptions.Log"/>.</param>
    /// <param name="cancellationToken">Stops the command.</param>
    /// <param name="onLine">Gets every line of both outputs as it comes, with the secrets in it. Must not throw.</param>
    /// <param name="variables">Further environment variables of the command, which are no secrets.</param>
    /// <exception cref="DockerException">The command is not installed or failed, and then the message ends with the last lines
    /// of its output, or this object was disposed.</exception>
    public async Task RunAsync(
        string operation,
        IReadOnlyList<string> arguments,
        IDictionary<string, string> secrets,
        CancellationToken cancellationToken,
        Action<string>? onLine = null,
        IDictionary<string, string>? variables = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var call = Begin(operation, secrets);
        await RunAsync(call, arguments, cancellationToken, onLine, variables).ConfigureAwait(false);
    }

    /// <summary>Runs <c>docker build</c> with these arguments.</summary>
    /// <returns>The id of the image.</returns>
    /// <inheritdoc cref="RunAsync(string, IReadOnlyList{string}, IDictionary{string, string}, CancellationToken, Action{string}, IDictionary{string, string})"/>
    public async Task<string> BuildAsync(
        string operation, IReadOnlyList<string> arguments, IDictionary<string, string> secrets, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var call = Begin(operation, secrets);
        using var idFile = new ImageIdFile(call.Operation, call.Log.Add);
        await RunAsync(call, ["build", "--iidfile", idFile.FullPath, .. arguments], cancellationToken).ConfigureAwait(false);
        return await idFile.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Kills the commands that still run, starts no more, and waits until they, their children and their files are gone.
    /// All their callers get a <see cref="DockerException"/>.</summary>
    /// <remarks>A process whose parent had already ended is not always found and may go on.</remarks>
    public async ValueTask DisposeAsync()
    {
        await _disposal.CancelAsync().ConfigureAwait(false);
        Task[] ends;
        lock (_sync)
            ends = [.. _calls.Select(c => c.Ended.Task)];

        await Task.WhenAll(ends).ConfigureAwait(false);
    }

    private Call Begin(string operation, IDictionary<string, string> secrets)
    {
        var call = new Call(this, operation, secrets);
        lock (_sync)
        {
            if (_disposal.IsCancellationRequested)
                throw DockerException.FailedTo(call.Operation, DockerException.ConnectionDisposed);

            _calls.Add(call);
        }

        return call;
    }

    private void End(Call call)
    {
        lock (_sync)
            _calls.Remove(call);

        call.Ended.SetResult();
        // Not before: the log may dispose this object and wait for that.
        foreach (var line in call.Log)
            options.Log?.Invoke(line);
    }

    private async Task RunAsync(
        Call call,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        Action<string>? onLine = null,
        IDictionary<string, string>? variables = null)
    {
        var lines = new Queue<string>();
        var outcome = "was cancelled";
        var started = Stopwatch.GetTimestamp();
        using var process = Start(call, arguments, variables);
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposal.Token);
        var reading = Task.WhenAll(ReadAsync(process.StandardOutput, lines, onLine), ReadAsync(process.StandardError, lines, onLine));
        try
        {
            await process.WaitForExitAsync(ending.Token).ConfigureAwait(false);
            outcome = $"ended with exit code {process.ExitCode}";
            await reading.WaitAsync(OutputTimeout, ending.Token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The command itself has ended, so all its lines have been read.
        }
        catch (OperationCanceledException exception)
        {
            Kill(process, call);
            // The end of the output is also the end of its children, which have it too. Yielding, because this can be the thread of the
            // cancellation, which has yet to stop the other commands.
            await Task.WhenAll(process.WaitForExitAsync(CancellationToken.None), reading)
                .WaitAsync(OutputTimeout, CancellationToken.None)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
            cancellationToken.ThrowIfCancellationRequested();
            throw DockerException.FailedTo(call.Operation, DockerException.ConnectionDisposed, exception);
        }
        finally
        {
            var command = string.Join(' ', arguments.Select(a => Quote(call.Mask.Apply(a))));
            call.Log.Add($"docker {command} {outcome} ({Stopwatch.GetElapsedTime(started).InMilliseconds()})");
        }

        if (process.ExitCode == 0)
            return;

        lock (lines)
            throw DockerException.FailedTo(
                call.Operation, string.Join('\n', [$"exit code {process.ExitCode}.", .. lines.Select(call.Mask.Apply)]));
    }

    private Process Start(Call call, IReadOnlyList<string> arguments, IDictionary<string, string>? variables)
    {
        var path = program
            ?? FindInPath()
            ?? throw DockerException.FailedTo(call.Operation, "the 'docker' command is not in PATH.");
        var start = new ProcessStartInfo(path, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        // With colors Compose refuses the option --progress plain.
        start.Environment["COMPOSE_ANSI"] = "never";
        foreach (var (name, value) in call.Secrets.Concat(variables ?? ReadOnlyDictionary<string, string>.Empty))
        {
            // On Windows a variable that is already there in another case would keep its name, and Compose prefers one of .env then.
            start.Environment.Remove(name);
            start.Environment[name] = value;
        }

        ChooseEngine(start.Environment);
        // Without BuildKit the command does not know the options of a build.
        start.Environment[BuildKitVariable] = "1";
        // Otherwise Compose 2.37 and 2.38 build images without the labels by which DockerComposeProject finds them.
        start.Environment.TryAdd("COMPOSE_BAKE", "false");
        try
        {
            var process = Process.Start(start)!;
            // A question, for example for a password, fails instead of waiting for an answer that nobody gives.
            process.StandardInput.Close();
            return process;
        }
        catch (Win32Exception exception)
        {
            throw DockerException.FailedTo(call.Operation, exception.Message, exception);
        }
    }

    private void ChooseEngine(IDictionary<string, string?> environment)
    {
        if (endpoint.Origin is { } origin)
        {
            SetEngineVariables(environment, origin);
            if (LeadsToTheEngine(environment))
                return;
        }

        SetEngineVariables(environment, [("DOCKER_HOST", ToDockerHost(endpoint)), .. endpoint.Tls?.Variables ?? []]);
        // The user has chosen it for the engine of the settings.
        environment.Remove(BuilderVariable);
    }

    private static void SetEngineVariables(IDictionary<string, string?> environment, IReadOnlyList<(string Name, string Value)> variables)
    {
        foreach (var name in EngineVariables)
            environment.Remove(name);

        foreach (var (name, value) in variables)
            environment[name] = value;
    }

    // A context may have got another address since, or lost its TLS, or be missing in the directory that DOCKER_CONFIG names now.
    private bool LeadsToTheEngine(IDictionary<string, string?> environment)
    {
        try
        {
            var now = EngineEndpointResolver.For(environment).Resolve(new DockerEngineOptions());
            return now.Address == endpoint.Address && now.Tls == endpoint.Tls;
        }
        catch (DockerException)
        {
            return false;
        }
    }

    // Windows and .NET on Linux look in the current directory first, where a checkout or a container may have put a program. It
    // would get the secrets.
    private static string? FindInPath() => (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split(Path.PathSeparator)
        // The shells of Windows accept quotes around a directory.
        .Select(d => OperatingSystem.IsWindows() ? d.Trim('"') : d)
        .Where(Path.IsPathFullyQualified)
        .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "docker.exe" : "docker"))
        .FirstOrDefault(IsProgram);

    private static bool IsProgram(string path)
    {
        try
        {
            return File.Exists(path)
                && (OperatingSystem.IsWindows()
                    || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);
        }
        catch (IOException)
        {
            // A link whose target is gone exists, but has no mode.
            return false;
        }
    }

    // The command knows one form of a pipe address and does not decode paths. For 0.0.0.0 it would look into the certificate, too.
    private static string ToDockerHost(EngineEndpoint endpoint) => endpoint.Address.Scheme switch
    {
        "npipe" => $"npipe:////./pipe/{Uri.UnescapeDataString(endpoint.Address.Segments[^1])}",
        "unix" => $"unix://{endpoint.Address.LocalPath}",
        _ => $"tcp://{endpoint.Host}:{endpoint.Address.Port}{endpoint.Address.AbsolutePath.TrimEnd('/')}",
    };

    /// <summary>Keeps the last lines of an output and closes it at its end.</summary>
    /// <remarks>On Windows reading blocks its thread, even <see cref="StreamReader.ReadLineAsync()"/>. A few builds at the same time
    /// would take the whole thread pool of a small machine, so every output has a thread of its own.</remarks>
    internal static Task ReadAsync(StreamReader output, Queue<string> lines, Action<string>? onLine = null) => Task.Factory.StartNew(
        () =>
        {
            // Disposing the process leaves its outputs open.
            using var _ = output;
            while (output.ReadLine() is { } line)
            {
                lock (lines)
                {
                    if (lines.Count == ReportedLines)
                        lines.Dequeue();

                    lines.Enqueue(line);
                }

                onLine?.Invoke(line);
            }
        },
        CancellationToken.None,
        TaskCreationOptions.LongRunning,
        TaskScheduler.Default);

    private static void Kill(Process process, Call call)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception)
        {
            call.Log.Add($"A cancelled docker command could not be killed and may still run: {exception.Message}");
        }
    }

    // Shows where an argument begins and ends. A line break in it would make two lines of the log.
    private static string Quote(string argument) =>
        argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"')
            ? argument
            : $"\"{argument.Replace("\"", "\\\"").ReplaceLineEndings("\\n")}\"";

    /// <summary>One use of the command: from before its start until it has ended and its files are gone.</summary>
    private sealed class Call(DockerCli cli, string operation, IDictionary<string, string> secrets) : IDisposable
    {
        public string Operation => Mask.Apply(operation);

        public IDictionary<string, string> Secrets => secrets;

        public SecretMask Mask { get; } = new(secrets.Values);

        /// <summary>Lines that the log gets after the end.</summary>
        public List<string> Log { get; } = [];

        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => cli.End(this);
    }
}
