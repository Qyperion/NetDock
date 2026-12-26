using NetDock.Logs;

using System.Net;

namespace NetDock.Containers;

public sealed partial class DockerContainer
{
    /// <summary>Waits until a line of the log contains a text, on standard output or standard error. Lines from before the last
    /// start do not count, so it works again after every restart.</summary>
    /// <remarks>Call it after <see cref="StartAsync"/>: waiting does not start the container.</remarks>
    /// <param name="text">What the line contains, with the same case.</param>
    /// <param name="timeout">Null for <see cref="DockerEngineOptions.ReadinessTimeout"/>, <see cref="Timeout.InfiniteTimeSpan"/>
    /// for no limit.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The first line that contains the text.</returns>
    /// <exception cref="ArgumentException"><paramref name="text"/> is empty or has a line break (<c>\n</c>) in it.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is zero, negative or more than 49 days.</exception>
    /// <exception cref="ContainerNotReadyException">The time ran out, the container stopped without writing the text, or it was
    /// never started.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public async Task<LogLine> WaitForLogAsync(string text, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        if (text.Contains('\n'))
            throw new ArgumentException("The text has a line break in it, and no line of the log has one.", nameof(text));

        return await WaitForLineAsync(
            $"write '{text}' to its log",
            l => l.Text.Contains(text, StringComparison.Ordinal),
            getsLinesOnce: false,
            timeout,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits until the log has a line that the caller recognizes, on standard output or standard error. Lines from before
    /// the last start do not count, so it works again after every restart.</summary>
    /// <remarks>Call it after <see cref="StartAsync"/>: waiting does not start the container.</remarks>
    /// <param name="isReady">Whether the container is ready when it writes this line. It gets the lines one after the other and
    /// each of them once, so it can also count them. Only a line that one run left unfinished comes again when the next run adds
    /// to it. An exception from it ends the wait and reaches the caller.</param>
    /// <param name="timeout">Null for <see cref="DockerEngineOptions.ReadinessTimeout"/>, <see cref="Timeout.InfiniteTimeSpan"/>
    /// for no limit.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The line for which <paramref name="isReady"/> returned true.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is zero, negative or more than 49 days.</exception>
    /// <exception cref="ContainerNotReadyException">The time ran out, the container stopped without writing such a line, or it was
    /// never started.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public async Task<LogLine> WaitForLogAsync(
        Func<LogLine, bool> isReady, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(isReady);
        return await WaitForLineAsync(
            "write the awaited line to its log", isReady, getsLinesOnce: true, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits until a published port answers an HTTP request.</summary>
    /// <remarks>Call it after <see cref="StartAsync"/>: waiting does not start the container. Every attempt asks the engine on
    /// which address and port of the host the container answers, because that can still change for a moment after a start, and
    /// after a quick restart on Docker Desktop for several seconds. It opens a new connection there, without a proxy, and fails
    /// without an answer within <see cref="DockerEngineOptions.HttpAttemptTimeout"/>; the next one follows after a short pause.
    /// Redirects are not followed.</remarks>
    /// <param name="containerPort">The TCP port in the container, which has to be published.</param>
    /// <param name="path">Path and query of the request.</param>
    /// <param name="timeout">Null for <see cref="DockerEngineOptions.ReadinessTimeout"/>, <see cref="Timeout.InfiniteTimeSpan"/>
    /// for no limit.</param>
    /// <param name="isReady">Whether the container is ready when it answers with this status. Null accepts the statuses of
    /// success; <c>_ => true</c> accepts every answer. An exception from it ends the wait and reaches the caller.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>Where the container has answered, as <see cref="GetHostEndpointAsync(int, CancellationToken)"/> tells it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is zero, negative or more than 49 days.</exception>
    /// <exception cref="ContainerNotReadyException">The time ran out, the container stopped, or it was never started. The last
    /// failed attempt is in the message.</exception>
    /// <exception cref="DockerException">The container runs and does not publish the port, or the engine refused or did not
    /// answer.</exception>
    public async Task<HostEndpoint> WaitForHttpAsync(
        int containerPort,
        string path = "/",
        TimeSpan? timeout = null,
        Func<HttpStatusCode, bool>? isReady = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        HostEndpoint? endpoint = null;
        await WaitAsync(
            $"answer GET {path} on port {containerPort} as expected",
            timeout,
            async wait =>
            {
                using var probe = new HttpProbe(isReady ?? IsSuccess, _engine.Options.HttpAttemptTimeout);
                return await PollAsync(wait, async token =>
                {
                    var inspection = await InspectAsync(token).ConfigureAwait(false);
                    if (inspection.FindOpenPort(containerPort) is { } port)
                    {
                        endpoint = GetEndpoint(port);
                        wait.LastFailure = await probe.TryAsync(new Uri($"http://{endpoint}/{path.TrimStart('/')}"), token).ConfigureAwait(false);
                        return wait.LastFailure is null;
                    }

                    // Between two runs and while the container is paused, no port is open, published or not.
                    if (inspection.State.Status != ContainerStatus.Running)
                        return false;

                    var failure = NoHostPort(containerPort, inspection);
                    if (!inspection.IsPublished(containerPort))
                        throw failure;

                    wait.LastFailure = failure;
                    return false;
                }).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        return endpoint!;
    }

    /// <summary>Waits until a process in the container listens on a TCP port that can be reached from outside the container.</summary>
    /// <remarks>
    /// <para>Call it after <see cref="StartAsync"/>: waiting does not start the container. An open port tells that the process
    /// listens, not that it already works.</para>
    /// <para>The port need not be published. Every attempt runs <c>cat</c> in the container to see its ports, because Docker itself
    /// accepts connections to a published port, even if nothing listens in the container. A port that is open only on a loopback
    /// address, such as <c>127.0.0.1</c>, does not count.</para>
    /// </remarks>
    /// <param name="containerPort">The TCP port in the container.</param>
    /// <param name="timeout">Null for <see cref="DockerEngineOptions.ReadinessTimeout"/>, <see cref="Timeout.InfiniteTimeSpan"/>
    /// for no limit.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="containerPort"/> is outside 1–65535, or
    /// <paramref name="timeout"/> is zero, negative or more than 49 days.</exception>
    /// <exception cref="ContainerNotReadyException">The time ran out, the container stopped, or it was never started. The last
    /// failed attempt is in the message.</exception>
    /// <exception cref="DockerException">The container has no program <c>cat</c>, which shows at once, or the engine refused or did
    /// not answer.</exception>
    public async Task WaitForPortAsync(int containerPort, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (containerPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(containerPort), containerPort, "Ports go from 1 to 65535.");

        await WaitAsync(
            $"listen on port {containerPort}",
            timeout,
            wait => PollAsync(wait, token => IsPortOpenAsync(wait, containerPort, token)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits until a command in the container ends with the exit code zero, for example <c>pg_isready</c>. It runs again after a
    /// short pause as long as it ends with another one.</summary>
    /// <remarks>Call it after <see cref="StartAsync"/>: waiting does not start the container. The arguments reach the program as they
    /// are, without a shell. When the wait ends before the command does, the command keeps running.</remarks>
    /// <param name="command">The program and its arguments.</param>
    /// <param name="timeout">Null for <see cref="DockerEngineOptions.ReadinessTimeout"/>, <see cref="Timeout.InfiniteTimeSpan"/>
    /// for no limit.</param>
    /// <param name="options">Another user, another directory or more environment variables. Null runs the command like the process
    /// of the container.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The outcome of the attempt that has succeeded.</returns>
    /// <exception cref="ArgumentException"><paramref name="command"/> or <paramref name="options"/> can never work, as in
    /// <see cref="ExecuteAsync"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is zero, negative or more than 49 days.</exception>
    /// <exception cref="ContainerNotReadyException">The time ran out, the container stopped, or it was never started. The message has
    /// the exit code and the output of the last attempt that has ended. One that was killed together with the container does not
    /// count.</exception>
    /// <exception cref="DockerException">The container has no such program, which shows at once, or the engine refused or did not
    /// answer.</exception>
    public async Task<ExecuteResult> WaitForCommandAsync(
        IReadOnlyList<string> command, TimeSpan? timeout = null, ExecuteOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new ExecuteOptions();
        ThrowIfInvalid(command, options);
        ExecuteResult? success = null;
        await WaitAsync(
            $"run '{command[0]}' successfully",
            timeout,
            wait => PollAsync(wait, async token =>
            {
                if (await TryExecuteAsync(wait, command, options, token).ConfigureAwait(false) is not { } result)
                    return false;

                if (result.ExitCode == 0)
                {
                    success = result;
                    return true;
                }

                var failure = result.ToException();
                // Docker writes in place of the output why the command does not run, and ends that with \r\n.
                var isFromDocker = result is { ExitCode: >= 126 and <= 128, Error: "" } && result.Output.EndsWith("\r\n", StringComparison.Ordinal);
                var wasKilled = result is { ExitCode: 137, Output: "", Error: "" };
                wait.LastKill = wasKilled ? failure : null;
                if (!isFromDocker && !wasKilled)
                    wait.LastFailure = failure;
                // Docker cannot run this program in the container, and waiting does not repair that. Its name follows, with some
                // characters escaped.
                else if (result.Output.Contains(" exec: \"", StringComparison.Ordinal))
                    throw failure;
                else if (result.Output.Contains("in a stopped state", StringComparison.Ordinal))
                    wait.LastRefusal = failure;
                else
                    wait.LastFailure ??= failure;

                return false;
            }),
            cancellationToken).ConfigureAwait(false);
        return success!;
    }

    /// <summary>Waits until the health check of the container passes.</summary>
    /// <remarks>Call it after <see cref="StartAsync"/>: waiting does not start the container. An unhealthy container does not end
    /// the wait, because a later check can still pass.</remarks>
    /// <param name="timeout">Null for <see cref="DockerEngineOptions.ReadinessTimeout"/>, <see cref="Timeout.InfiniteTimeSpan"/>
    /// for no limit.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is zero, negative or more than 49 days.</exception>
    /// <exception cref="ContainerNotReadyException">The time ran out, the container stopped, or it was never started. What the
    /// last check printed is in the message.</exception>
    /// <exception cref="DockerException">The container has no health check, which shows at once, or the engine refused or
    /// did not answer.</exception>
    public Task WaitForHealthyAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        WaitAsync(
            "become healthy",
            timeout,
            wait => PollAsync(
                wait,
                async token => (await GetStateAsync(token).ConfigureAwait(false)).Health switch
                {
                    ContainerHealth.None => throw new DockerException($"Container {_label} has no health check."),
                    var health => health == ContainerHealth.Healthy,
                }),
            cancellationToken);

    /// <summary>Waits until the container stops, by itself or because somebody stops it. One that already stopped ends the wait at
    /// once. A job that may take longer than <see cref="DockerEngineOptions.ReadinessTimeout"/>, one minute by default, needs a
    /// timeout of its own.</summary>
    /// <param name="timeout">Null for <see cref="DockerEngineOptions.ReadinessTimeout"/>, <see cref="Timeout.InfiniteTimeSpan"/>
    /// for no limit.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The exit code of its process.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is zero, negative or more than 49 days.</exception>
    /// <exception cref="ContainerNotReadyException">The time ran out while the container still ran, or it was never
    /// started.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public async Task<int> WaitForExitAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var exitCode = 0;
        await WaitAsync(
            "stop",
            timeout,
            async wait =>
            {
                exitCode = await wait.Exit.ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        return exitCode;
    }

    /// <summary>Waits until a check of the caller succeeds. It is repeated after a short pause as long as it returns false or
    /// throws.</summary>
    /// <remarks>Call it after <see cref="StartAsync"/>: waiting does not start the container. When the time is up, or when the
    /// container stops or has already stopped, the wait ends without waiting for a check that is still running.</remarks>
    /// <param name="condition">Whether the container is ready. Its token is cancelled when the wait ends.</param>
    /// <param name="timeout">Null for <see cref="DockerEngineOptions.ReadinessTimeout"/>, <see cref="Timeout.InfiniteTimeSpan"/>
    /// for no limit.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is zero, negative or more than 49 days.</exception>
    /// <exception cref="ContainerNotReadyException">The time ran out, the container stopped, or it was never started. If the last
    /// check threw an exception, that is in the message and the <see cref="Exception.InnerException"/>.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public async Task WaitUntilAsync(
        Func<CancellationToken, Task<bool>> condition, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        await WaitAsync(
            "meet the condition",
            timeout,
            wait => PollAsync(wait, async token =>
            {
                var isMet = false;
                Exception? failure = null;
                try
                {
                    // On a thread of its own, because the check may block it. A few of them would take the whole thread pool of a small
                    // machine, and with it the time limit.
                    isMet = await Task.Factory
                        .StartNew(
                            () => condition(token),
                            token,
                            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
                            TaskScheduler.Default)
                        .Unwrap()
                        .ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    failure = exception;
                }

                // A check that ends because the wait is over tells nothing.
                if (!token.IsCancellationRequested)
                    wait.LastFailure = failure;

                return isMet;
            }),
            cancellationToken).ConfigureAwait(false);
    }

    // Null if the engine refuses the command at the moment, for example because the container is paused or about to stop.
    // LastFailure then keeps what an earlier attempt has seen.
    private async Task<ExecuteResult?> TryExecuteAsync(
        Wait wait, IReadOnlyList<string> command, ExecuteOptions? options, CancellationToken cancellationToken)
    {
        try
        {
            return await ExecuteAsync(command, options, cancellationToken).ConfigureAwait(false);
        }
        catch (DockerException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            wait.LastRefusal = exception;
            return null;
        }
        catch (DockerException exception)
        {
            wait.LastFailure ??= exception;
            return null;
        }
    }

    // Whether others can connect to the port.
    private async Task<bool> IsPortOpenAsync(Wait wait, int containerPort, CancellationToken cancellationToken)
    {
        string[] command = ["cat", "/proc/net/tcp", "/proc/net/tcp6"];
        if (await TryExecuteAsync(wait, command, options: null, cancellationToken).ConfigureAwait(false) is not { } result)
            return false;

        // Only the words of Docker tell: the exit code can be the same when the container is about to stop.
        if (result.Output.Contains("not found in $PATH", StringComparison.Ordinal))
            throw new DockerException(
                $"Container {_label} has no program 'cat', which is needed to see its ports. Wait with {nameof(WaitForLogAsync)}, "
                + $"{nameof(WaitForHttpAsync)}, {nameof(WaitForHealthyAsync)} or {nameof(WaitUntilAsync)} instead.");

        // Without IPv6 in the kernel cat fails as well, but only after it has printed the first table.
        if (!result.Output.Contains("local_address", StringComparison.Ordinal))
        {
            var failure = new DockerException($"'cat' ended with exit code {result.ExitCode}. {result.Output}{result.Error}".TrimEnd());
            // Only cat itself writes an error. Without one Docker did not start it, or it was killed.
            if (result.Error.Length == 0)
                wait.LastRefusal = failure;
            else
                wait.LastFailure ??= failure;

            return false;
        }

        var listeners = SocketTable.FindListeners(result.Output);
        var open = listeners.Where(l => !IPAddress.IsLoopback(l.Address)).Select(l => l.Port).Distinct().Order().ToArray();
        if (open.Contains(containerPort))
            return true;

        var unreachable = string.Join(" and ", listeners.Where(l => l.Port == containerPort).Select(l => l.Address).Distinct());
        wait.LastFailure = new DockerException(unreachable == ""
            ? $"Nothing listens on port {containerPort}. Ports that can be reached from outside: "
                + $"{(open.Length == 0 ? "none" : string.Join(", ", open))}."
            : $"Port {containerPort} is open only on {unreachable}, which nobody outside the container can reach.");
        return false;
    }

    // The log may have to be read more than once, for example when the container stops. With getsLinesOnce, isReady gets no line
    // again that it knows. A check that only looks for a text gets all of them, because a rotated log can be shorter than before.
    private async Task<LogLine> WaitForLineAsync(
        string goal, Func<LogLine, bool> isReady, bool getsLinesOnce, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        LogLine? found = null;
        // Of each source, because only the lines of one source have the same order whenever the log is read.
        var seen = new (int Count, LogLine? Last)[2];
        var isChecking = false;
        await WaitAsync(
            goal,
            timeout,
            async wait =>
            {
                // Between two runs under a restart policy the log ends, and the next run needs a new request.
                var log = new LogOptions { Follow = true, Since = wait.LogStart };
                var attempt = Task.FromResult(false);
                if (await PollAsync(wait, token => attempt = FindAsync(wait, log, token)).ConfigureAwait(false))
                    return true;

                // The container has stopped, perhaps while isReady looked at a line. Its answer and its exception still count.
                await ((Task)attempt.WaitAsync(wait.Token)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (isChecking)
                    return await attempt.WaitAsync(wait.Token).ConfigureAwait(false);

                // Perhaps the last lines were not read.
                return await FindAsync(wait, log with { Follow = false }, wait.Token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        return found!;

        async Task<bool> FindAsync(Wait wait, LogOptions options, CancellationToken token)
        {
            var read = new int[seen.Length];
            try
            {
                await foreach (var line in ReadLogsAsync(options, token).ConfigureAwait(false))
                {
                    var source = (int)line.Source;
                    var number = ++read[source];
                    var (count, last) = seen[source];
                    // The last line may have grown: a run can end inside a line, and the next one goes on with it.
                    if (getsLinesOnce && (number < count || (number == count && line == last)))
                        continue;

                    isChecking = true;
                    if (isReady(line))
                    {
                        found = line;
                        return true;
                    }

                    isChecking = false;
                    seen[source] = (number, line);
                }

                return false;
            }
            catch (DockerException exception) when (!isChecking && exception.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
            {
                // Somebody is removing the container, or tried to. If it has stopped, its exit code is on the way.
                wait.LastFailure = exception;
                return false;
            }
        }
    }

    private static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;
}
