using NetDock.Engine;

using System.Net;

namespace NetDock.Containers;

/// <summary>A container that <see cref="DockerEngine.CreateContainerAsync"/> created, or that
/// <see cref="DockerEngine.GetContainerAsync"/>, <see cref="DockerEngine.GetOrCreateContainerAsync"/> or a
/// <see cref="Compose.DockerComposeProject"/> found. Disposing it removes the container, running or not, only if this object comes from
/// <see cref="DockerEngine.CreateContainerAsync"/>.</summary>
/// <remarks><see cref="StartAsync"/>, <see cref="StopAsync"/>, <see cref="KillAsync"/>, <see cref="PauseAsync"/>,
/// <see cref="UnpauseAsync"/> and <see cref="RemoveAsync"/> succeed when the container is already in the state to which they lead.
/// Safe to use from several threads.</remarks>
public sealed partial class DockerContainer : IAsyncDisposable
{
    private readonly DockerEngine _engine;
    private readonly string _label;
    private readonly bool _isCreator;

    // Its id never comes back, so then there is nothing left to remove.
    private volatile bool _isGone;

    // The image stands beside the name in messages. It is given for a name that Docker chose, which tells nobody which container is
    // meant. Without isCreator disposing leaves the container alone.
    internal DockerContainer(DockerEngine engine, string id, string name, string? image = null, bool isCreator = false)
    {
        _engine = engine;
        _isCreator = isCreator;
        _label = image is null ? $"'{name}'" : $"'{name}' of image '{image}'";
        Id = id;
        Name = name;
    }

    /// <summary>The full id.</summary>
    public string Id { get; }

    /// <summary>The name, also when Docker chose it.</summary>
    public string Name { get; }

    /// <summary>Tells what the container is doing now.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="DockerException">The engine refused, for example because the container no longer exists
    /// (<see cref="HttpStatusCode.NotFound"/>), or did not answer.</exception>
    public async Task<ContainerState> GetStateAsync(CancellationToken cancellationToken = default) =>
        (await InspectAsync(cancellationToken).ConfigureAwait(false)).ToState();

    /// <summary>Starts the container, for the first time or again; one that already runs stays as it is.</summary>
    /// <remarks>Returns when the process has started, not when it is ready: see <see cref="WaitForLogAsync(string, TimeSpan?, CancellationToken)"/>,
    /// <see cref="WaitForHttpAsync"/>, <see cref="WaitForPortAsync"/>, <see cref="WaitForCommandAsync"/> and
    /// <see cref="WaitForHealthyAsync"/>. If the container is <see cref="ContainerStatus.Restarting"/>, it returns at once, although no
    /// process runs yet.</remarks>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="DockerException">The engine refused, for example because the container or its network does not exist
    /// (<see cref="HttpStatusCode.NotFound"/>), the container is paused (<see cref="HttpStatusCode.Conflict"/>) or a host port is in
    /// use, or did not answer.</exception>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        // Records when the last run ended, so ChosenPorts can tell its ports from new ones.
        if (_engine.IsDockerDesktop)
            await InspectAsync("start", cancellationToken).ConfigureAwait(false);

        await ChangeAsync(HttpMethod.Post, "/start", "start", [HttpStatusCode.NotModified], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks the process to end and kills it when the time is up. The container stays and can start again.</summary>
    /// <param name="timeout">How long the process may take, rounded up to seconds. Zero kills it at once,
    /// <see cref="Timeout.InfiniteTimeSpan"/> never. Null leaves it to the container or the engine: normally ten seconds, but only
    /// three on Docker Desktop. For a container with a long <c>StopTimeout</c> of its own, give the time here or a
    /// <see cref="DockerEngineOptions.RequestTimeout"/> that is longer.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative, but not
    /// <see cref="Timeout.InfiniteTimeSpan"/>, or more than 49 days.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public async Task StopAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var query = "";
        var extraTime = TimeSpan.Zero;
        if (timeout is { } given)
        {
            if (given != TimeSpan.Zero && !TimeLimit.IsValid(given))
                throw new ArgumentOutOfRangeException(
                    nameof(timeout), given, $"Zero kills the process at once. Any other timeout {TimeLimit.Requirement}.");

            // The engine counts in whole seconds, and -1 is no limit.
            var isUnlimited = given == Timeout.InfiniteTimeSpan;
            extraTime = isUnlimited ? given : TimeSpan.FromSeconds(Math.Ceiling(given.TotalSeconds));
            query = isUnlimited ? "?t=-1" : $"?t={extraTime.TotalSeconds}";
        }

        HttpStatusCode[] accepted = [HttpStatusCode.NotModified, HttpStatusCode.NotFound];
        await ChangeAsync(HttpMethod.Post, $"/stop{query}", "stop", accepted, cancellationToken, extraTime).ConfigureAwait(false);
    }

    /// <summary>Kills the process at once, without a chance to finish its work. The container stays and can start
    /// again.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public Task KillAsync(CancellationToken cancellationToken = default) =>
        // Conflict: the container does not run.
        ChangeAsync(HttpMethod.Post, "/kill", "kill", [HttpStatusCode.Conflict, HttpStatusCode.NotFound], cancellationToken);

    /// <summary>Suspends all processes of the container until <see cref="UnpauseAsync"/>. Clients can still connect to a server in
    /// it, but get no answer.</summary>
    /// <remarks>A paused container can be stopped, killed and removed. <see cref="StartAsync"/> and <see cref="ExecuteAsync"/> fail,
    /// and so does <see cref="GetHostEndpointAsync(int, CancellationToken)"/> on Docker Desktop, so call that before.</remarks>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="DockerException">The engine refused, for example because the container does not run
    /// (<see cref="HttpStatusCode.Conflict"/>), or did not answer.</exception>
    public Task PauseAsync(CancellationToken cancellationToken = default) =>
        ChangeToAsync(ContainerStatus.Paused, "pause", cancellationToken);

    /// <summary>Lets the processes of a paused container go on. Now they also answer what clients have sent meanwhile.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="DockerException">The engine refused, for example because the container does not run, or did not
    /// answer.</exception>
    public Task UnpauseAsync(CancellationToken cancellationToken = default) =>
        ChangeToAsync(ContainerStatus.Running, "unpause", cancellationToken);

    /// <summary>Removes the container, running or not, together with its anonymous volumes.</summary>
    /// <remarks>A process that still runs is killed and cannot save anything. Call <see cref="StopAsync"/> before to let it
    /// finish. If somebody else is already removing the container, waits until it is gone.</remarks>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public Task RemoveAsync(CancellationToken cancellationToken = default) => RemoveUntilGoneAsync(cancellationToken);

    /// <summary>Removes the container as <see cref="RemoveAsync"/> does, if this object comes from
    /// <see cref="DockerEngine.CreateContainerAsync"/>. Otherwise the container stays.</summary>
    /// <remarks>The removal kills a process that still runs. Never throws: a failure goes to
    /// <see cref="DockerEngineOptions.CleanupFailed"/>.</remarks>
    public ValueTask DisposeAsync() => _isCreator ? _engine.CleanUpAsync(RemoveAsync) : ValueTask.CompletedTask;

    /// <returns>Whether this call removed the container, and not somebody else.</returns>
    internal async Task<bool> RemoveUntilGoneAsync(CancellationToken cancellationToken)
    {
        var isRemover = false;
        try
        {
            while (!_isGone)
            {
                var status = await ChangeAsync(
                        HttpMethod.Delete, "?force=true&v=true", "remove", [HttpStatusCode.Conflict, HttpStatusCode.NotFound], cancellationToken)
                    .ConfigureAwait(false);
                isRemover = status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
                // Another request is removing the container, which keeps its name and its network until the end. If that request
                // fails, the next round tries again.
                if (status != HttpStatusCode.Conflict || await WaitForRemovalAsync(cancellationToken).ConfigureAwait(false))
                    _isGone = true;
            }
        }
        catch (DockerException) when (_isGone)
        {
            // Another call on this object has removed it, and then the connection was disposed.
        }

        _engine.ForgetPorts(Id);
        return isRemover;
    }

    // Returns false when the removal has failed.
    private async Task<bool> WaitForRemovalAsync(CancellationToken cancellationToken)
    {
        try
        {
            var end = await _engine.Client.SendAsync(
                new EngineRequest(HttpMethod.Post, $"containers/{Id}/wait?condition=removed", $"wait for the removal of container {_label}"),
                ContainerJsonContext.Default.ContainerExit,
                cancellationToken).ConfigureAwait(false);
            return end.Error is null;
        }
        catch (DockerException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return true;
        }
    }

    internal Task<ContainerInspection> InspectAsync(CancellationToken cancellationToken) => InspectAsync("inspect", cancellationToken);

    // The verb tells what fails when the engine refuses.
    private async Task<ContainerInspection> InspectAsync(string verb, CancellationToken cancellationToken)
    {
        var (inspection, date) = await _engine.Client.SendWithDateAsync(
            new EngineRequest(HttpMethod.Get, $"containers/{Id}/json", $"{verb} container {_label}"),
            ContainerJsonContext.Default.ContainerInspection,
            cancellationToken).ConfigureAwait(false);
        return HideEarlierPorts(inspection, date);
    }

    /// <summary>See <see cref="ChosenPorts.HideEarlierPorts"/>. Other engines name the right ports as soon as the container
    /// runs.</summary>
    internal ContainerInspection HideEarlierPorts(ContainerInspection inspection, DateTimeOffset? date) =>
        _engine.IsDockerDesktop ? _engine.GetPorts(Id).HideEarlierPorts(inspection, date) : inspection;

    // The engine refuses to pause a paused container with 409 and to unpause a running one with 500. A container that does not run
    // gets the same answers, so only the state tells the two cases apart.
    private async Task ChangeToAsync(ContainerStatus wanted, string verb, CancellationToken cancellationToken)
    {
        try
        {
            await ChangeAsync(HttpMethod.Post, $"/{verb}", verb, [], cancellationToken).ConfigureAwait(false);
        }
        catch (DockerException exception) when (exception.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.InternalServerError)
        {
            if ((await InspectAsync(verb, cancellationToken).ConfigureAwait(false)).State.Status != wanted)
                throw;
        }
    }

    // With an accepted status the engine says that the container is already in the wanted state or on its way there.
    private Task<HttpStatusCode> ChangeAsync(
        HttpMethod method, string action, string verb, HttpStatusCode[] accepted, CancellationToken cancellationToken, TimeSpan extraTime = default)
    {
        var request = new EngineRequest(method, $"containers/{Id}{action}", $"{verb} container {_label}")
        {
            AlsoAccepted = accepted,
            ExtraTime = extraTime,
        };
        return _engine.Client.SendAsync(request, cancellationToken);
    }
}
