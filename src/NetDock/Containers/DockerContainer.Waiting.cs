using NetDock.Engine;
using NetDock.Logs;

using System.Diagnostics;
using System.Text;

namespace NetDock.Containers;

// What all WaitFor… methods have in common: the time limit, the watch over the container and the report of a failure.
public sealed partial class DockerContainer
{
    private const int ReportedLogLines = 50;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan LogMargin = TimeSpan.FromMilliseconds(50);

    /// <summary>Tells the state of the container, its last health check and how its log ends. Never throws.</summary>
    /// <param name="ofAllRuns">Whether the log of earlier runs counts, too, and not only that of the last one.</param>
    /// <returns>Lines for the end of a message, each after a line break.</returns>
    internal Task<string> ReportAsync(bool ofAllRuns) => ReportAsync(wait: null, CancellationToken.None, ofAllRuns);

    // Waits until a goal is reached. Fails when the time is up, and at once when the container was never started or has stopped.
    // The goal completes the sentence "The container did not …", for example "become healthy". reachAsync returns true as soon as
    // it is reached, and false when the container stops before.
    private async Task WaitAsync(string goal, TimeSpan? timeout, Func<Wait, Task<bool>> reachAsync, CancellationToken cancellationToken)
    {
        var limit = timeout ?? _engine.Options.ReadinessTimeout;
        if (!TimeLimit.IsValid(limit))
            throw new ArgumentOutOfRangeException(nameof(timeout), limit, $"The timeout {TimeLimit.Requirement}.");

        var start = Stopwatch.GetTimestamp();
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ending.CancelAfter(limit);
        Wait? wait = null;
        string failure;
        int? exitCode = null;
        Exception? cause;
        try
        {
            var state = await GetStateAsync(ending.Token).ConfigureAwait(false);
            if (state.StartedAt is null)
                throw new ContainerNotReadyException($"Container {_label} was never started, so it cannot {goal}.", Name);

            wait = new Wait(FindLogStart(state), WatchAsync(ending.Token), ending.Token);
            if (await reachAsync(wait).ConfigureAwait(false))
                return;

            exitCode = await wait.Exit.ConfigureAwait(false);
            failure = $"stopped with exit code {exitCode} before it could {goal}. The wait took {Stopwatch.GetElapsedTime(start).InSeconds()}.";
            cause = wait.LastFailure;
        }
        catch (Exception exception) when (ending.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            failure = $"did not {goal} within {limit.InSeconds()}.";
            cause = exception is OperationCanceledException ? wait?.LastKill ?? wait?.LastFailure ?? wait?.LastRefusal : exception;
        }
        finally
        {
            await ending.CancelAsync().ConfigureAwait(false);
            if (wait is not null)
                await ((Task)wait.Exit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        var report = await ReportAsync(wait, cancellationToken).ConfigureAwait(false);
        var attempt = cause is null ? "" : $"\nLast attempt: {cause.Message}";
        throw new ContainerNotReadyException($"Container {_label} {failure}{attempt}{report}", Name, timedOut: exitCode is null, exitCode, cause);
    }

    // Repeats a check until it succeeds or the container stops, and returns whether it succeeded.
    private static async Task<bool> PollAsync(Wait wait, Func<CancellationToken, Task<bool>> isReadyAsync)
    {
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(wait.Token);
        var polling = RepeatAsync(ending.Token);
        var first = await Task.WhenAny(polling, wait.Exit).ConfigureAwait(false);
        await ending.CancelAsync().ConfigureAwait(false);
        await polling.ConfigureAwait(first == polling ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.SuppressThrowing);
        return first == polling;

        async Task RepeatAsync(CancellationToken cancellationToken)
        {
            // WaitAsync lets go of a check that ignores its token.
            while (!await CheckAsync(cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false))
                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }

        Task<bool> CheckAsync(CancellationToken cancellationToken)
        {
            var check = isReadyAsync(cancellationToken);
            // Nobody else looks at the exception of a check that fails when the wait is over.
            _ = check.ContinueWith(c => c.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return check;
        }
    }

    // Returns the exit code when the process has ended. Opened instead of sent, because SendAsync gives up after RequestTimeout.
    private async Task<int> WatchAsync(CancellationToken cancellationToken)
    {
        var request = new EngineRequest(HttpMethod.Post, $"containers/{Id}/wait?condition=not-running", $"watch container {_label}");
        var exit = await _engine.Client.OpenAsync(request, ContainerJsonContext.Default.ContainerExit, cancellationToken).ConfigureAwait(false);
        return exit.Error is null ? exit.StatusCode : throw DockerException.FailedTo(request.Operation, exit.Error.Message);
    }

    // Tells what the container is doing now, what its last health check printed and how its log ends. Never throws for a reason of
    // its own: it must not hide the failure that it explains. The wait is null when it did not get to know the start.
    private async Task<string> ReportAsync(Wait? wait, CancellationToken cancellationToken, bool ofAllRuns = false)
    {
        var report = new StringBuilder();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_engine.ReportTimeout);
        try
        {
            var inspection = await InspectAsync(limit.Token).ConfigureAwait(false);
            var state = inspection.ToState();
            report.Append($"\nState: {state.Status}");
            if (state.ExitCode is { } exitCode)
                report.Append($", exit code {exitCode}");

            // As long as a run goes on, Docker Engine 23 tells this about the one before.
            var isRunning = state.Status is ContainerStatus.Running or ContainerStatus.Paused;
            if (inspection.State.OOMKilled && (!isRunning || _engine.ClearsOutOfMemory))
                report.Append(", a process was killed because the memory was used up");

            if (state.Health != ContainerHealth.None)
                report.Append($", health check {state.Health}");

            var logStart = ofAllRuns ? null : wait is null ? FindLogStart(state) : wait.LogStart;
            if (inspection.State.Health?.Log?.LastOrDefault(c => logStart is null || c.Start >= logStart) is { } check)
            {
                var output = check.Output.Trim();
                report.Append($"\nLast health check, exit code {check.ExitCode}{(output.Length == 0 ? ", no output" : $": {output}")}");
            }

            var options = new LogOptions { Since = logStart, Tail = ReportedLogLines };
            var lines = 0;
            await foreach (var line in ReadLogsAsync(options, limit.Token).ConfigureAwait(false))
                report.Append(lines++ == 0 ? "\nEnd of its log:\n" : "\n").Append(line.Text);

            if (lines == 0)
                report.Append("\nIts log is empty.");
        }
        catch (Exception exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reason = exception is OperationCanceledException ? $"no answer within {_engine.ReportTimeout.InSeconds()}." : exception.Message;
            report.Append($"\nThe rest is unknown: {reason}");
        }

        return report.ToString();
    }

    // Engines before 27 note StartedAt slightly after the process has begun, so the log is read from a little earlier. Null: it
    // never stopped, so all of the log counts.
    private static DateTimeOffset? FindLogStart(ContainerState state)
    {
        if (state.FinishedAt is not { } finishedAt)
            return null;

        var isStopBeforeStart = finishedAt < state.StartedAt;
        // Halfway between the last stop and this start.
        if (isStopBeforeStart && state.Status is ContainerStatus.Running or ContainerStatus.Paused)
            return finishedAt + (state.StartedAt - finishedAt) / 2;

        // Stopped, and the stop before this start is no longer known, so 50 ms, which is less than any pause between two runs. These
        // engines can note the start of a short run even after its end.
        return (isStopBeforeStart ? finishedAt : state.StartedAt) - LogMargin;
    }

    // A wait in progress. LogStart is null when all of the log counts, Exit ends with the exit code when the container stops, and
    // the token is cancelled when the time is up or the caller gives up.
    private sealed record Wait(DateTimeOffset? LogStart, Task<int> Exit, CancellationToken Token)
    {
        // Why the last attempt did not reach the goal, if there are attempts.
        public Exception? LastFailure { get; set; }

        // The last attempt, if its command was killed without a word. When the container has stopped, that is why, and it tells nothing.
        public Exception? LastKill { get; set; }

        // The last attempt that Docker did not let begin, for example because the container is paused. It counts if nothing else is
        // known, and like a kill it tells nothing when the container has stopped.
        public Exception? LastRefusal { get; set; }
    }
}
