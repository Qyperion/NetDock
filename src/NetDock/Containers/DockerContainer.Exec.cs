using NetDock.Engine;
using NetDock.Logs;

using System.Buffers;
using System.Net.Http.Json;
using System.Text;

namespace NetDock.Containers;

public sealed partial class DockerContainer
{
    // Between two questions whether a command has ended. Each pause is twice as long as the one before.
    private static readonly TimeSpan ShortestExitPause = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan LongestExitPause = TimeSpan.FromMilliseconds(500);

    /// <summary>Runs a command in the running container and waits until it ends, however long it takes.</summary>
    /// <remarks>
    /// <para>The arguments reach the program as they are, without a shell. Cancelling ends the wait, not the command.</para>
    /// <para>A nonzero exit code is a result, not an exception: see <see cref="ExecuteResult.EnsureSuccess"/>. If Docker cannot run
    /// the program, for example because there is none with this name, the exit code is 126 to 128, and
    /// <see cref="ExecuteResult.Output"/> has the reason. Older engines do the same for a user whom the container does not
    /// know. For a script with Windows line endings newer engines give 255, and the reason is in
    /// <see cref="ExecuteResult.Error"/>.</para>
    /// <para>With Docker Engine 25 this may never return if the command stops its own container, as <c>redis-cli shutdown</c> does. Call
    /// <see cref="StopAsync"/> instead.</para>
    /// </remarks>
    /// <param name="command">The program and its arguments.</param>
    /// <param name="options">Another user, another directory or more environment variables. Null runs the command like the process
    /// of the container.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="ArgumentException"><paramref name="command"/> is empty or has a null in it,
    /// <see cref="ExecuteOptions.Environment"/> has an empty name, a name with <c>=</c> in it or a null value,
    /// <see cref="ExecuteOptions.User"/> is empty, or <see cref="ExecuteOptions.WorkingDirectory"/> is no absolute path.</exception>
    /// <exception cref="DockerException">The engine refused, for example because the container does not run or is paused
    /// (<see cref="System.Net.HttpStatusCode.Conflict"/>) or, on newer engines, does not know the user, or did not answer, or the
    /// connection broke.</exception>
    public async Task<ExecuteResult> ExecuteAsync(
        IReadOnlyList<string> command, ExecuteOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new ExecuteOptions();
        ThrowIfInvalid(command, options);

        // Only the program: its arguments can be secrets.
        var name = $"'{command[0]}' in container {_label}";
        var operation = $"run {name}";
        var body = new ExecMessages.Command
        {
            Cmd = command,
            Env = [.. options.Environment.Select(v => $"{v.Key}={v.Value}")],
            User = options.User,
            WorkingDir = options.WorkingDirectory,
        };
        var create = new EngineRequest(HttpMethod.Post, $"containers/{Id}/exec", operation)
        {
            Content = JsonContent.Create(body, ContainerJsonContext.Default.Command),
        };
        var exec = await _engine.Client.SendAsync(create, ContainerJsonContext.Default.Created, cancellationToken).ConfigureAwait(false);
        var (output, error) = await ReadExecOutputAsync(exec.Id, operation, cancellationToken).ConfigureAwait(false);
        var exitCode = await ReadExecExitCodeAsync(exec.Id, operation, cancellationToken).ConfigureAwait(false);
        return new ExecuteResult(exitCode, output, error) { Command = name };
    }

    private static void ThrowIfInvalid(IReadOnlyList<string> command, ExecuteOptions options)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Count == 0)
            throw new ArgumentException("The command is empty.", nameof(command));

        // The engine would run it with an empty string there.
        if (command.Any(a => a is null))
            throw new ArgumentException("The command has a null in it.", nameof(command));

        OptionCheck.ThrowIfBlank<ExecuteOptions>(options.User, nameof(options.User));
        OptionCheck.ThrowIfBlank<ExecuteOptions>(options.WorkingDirectory, nameof(options.WorkingDirectory));
        if (options.WorkingDirectory?.StartsWith('/') == false)
            throw OptionCheck.Invalid<ExecuteOptions>(
                nameof(options.WorkingDirectory), $"'{options.WorkingDirectory}' is no absolute path in a container");

        OptionCheck.ThrowIfInvalid<ExecuteOptions>(options.Environment, nameof(options.Environment));
    }

    private async Task<(string Output, string Error)> ReadExecOutputAsync(string execId, string operation, CancellationToken cancellationToken)
    {
        var start = new EngineRequest(HttpMethod.Post, $"exec/{execId}/start", operation)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        using var answer = await _engine.Client.OpenAsync(start, cancellationToken).ConfigureAwait(false);
        var stream = await answer.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        // Without a terminal the output is always multiplexed, although the engine calls it a raw stream here.
        var reader = new OutputReader(stream, isMultiplexed: true, operation);
        var output = new ArrayBufferWriter<byte>();
        var error = new ArrayBufferWriter<byte>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false) is (var source, { IsEmpty: false } bytes))
            (source == LogSource.Error ? error : output).Write(bytes.Span);

        return (Encoding.UTF8.GetString(output.WrittenSpan), Encoding.UTF8.GetString(error.WrittenSpan));
    }

    // An engine may end the output before it has noted the end of the command, and a command may close its outputs itself.
    private async Task<int> ReadExecExitCodeAsync(string execId, string operation, CancellationToken cancellationToken)
    {
        var inspect = new EngineRequest(HttpMethod.Get, $"exec/{execId}/json", operation);
        for (var pause = ShortestExitPause; ; pause = 2 * pause < LongestExitPause ? 2 * pause : LongestExitPause)
        {
            var progress = await _engine.Client.SendAsync(inspect, ContainerJsonContext.Default.Progress, cancellationToken).ConfigureAwait(false);
            if (!progress.Running)
                return progress.ExitCode ?? throw DockerException.FailedTo(operation, "the engine knows no exit code.");

            await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
        }
    }
}
