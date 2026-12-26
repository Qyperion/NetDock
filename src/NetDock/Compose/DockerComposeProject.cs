using NetDock.Containers;
using NetDock.Engine;
using NetDock.Networks;
using NetDock.Volumes;

using System.Net;
using System.Text;
using System.Text.Json.Serialization.Metadata;

namespace NetDock.Compose;

/// <summary>The services that <see cref="DockerEngine.StartComposeProjectAsync"/> started. Disposing it removes what Docker Compose
/// created for them, as <see cref="RemoveAsync"/> does.</summary>
/// <remarks>Safe to use from several threads.</remarks>
public sealed class DockerComposeProject : IAsyncDisposable
{
    private const string ProjectLabel = "com.docker.compose.project";
    private const string ServiceLabel = "com.docker.compose.service";

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(0.5);

    // How long nothing may come before more does. With 66 containers on the way at the same time it was 1.6 s.
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(2);

    // The same while a container is missing that Compose has announced. With two complete test runs on one machine it was more than
    // two seconds until the first one came.
    private static readonly TimeSpan LongestPauseBeforeContainer = TimeSpan.FromSeconds(6);

    // The engine creates one network after the other, for everybody. One never comes if there is no address left for it.
    private static readonly TimeSpan LongestQueue = TimeSpan.FromSeconds(30);

    private readonly DockerEngine _engine;

    // Stands for the volume that holds the name when there is none. Null for a name of the library, which nobody else can take.
    private readonly DockerVolume? _nobody;

    // The volume of this start. Null before it has taken the name, and for a name of the library.
    private DockerVolume? _nameHolder;

    // What has the name after that belongs to somebody else.
    private volatile bool _isGone;

    // The file is given for a name that the library chose, which tells nobody which project is meant.
    internal DockerComposeProject(DockerEngine engine, string name, string? file = null)
    {
        _engine = engine;
        Name = name;
        Label = file is null ? $"Compose project '{name}'" : $"Compose project '{name}' of '{file}'";
        // No volume has this creation, so whoever takes the name is somebody else.
        _nobody = file is null ? new DockerVolume(engine, new VolumeDescription(NameHolder, new(Creation: "")), isCreator: false) : null;
    }

    /// <summary>The name, with which Docker begins those of the containers, networks and volumes.</summary>
    public string Name { get; }

    /// <summary>What messages call it.</summary>
    internal string Label { get; }

    // The volume that holds a name which the caller has chosen.
    private string NameHolder => $"{Name}_netdock";

    private string Removal => $"remove {Label}";

    /// <summary>Finds the container of a service, running or not. If the service has several, this is the first one.</summary>
    /// <remarks>Disposing the result leaves the container as it is, because it belongs to the project.</remarks>
    /// <param name="service">The name of the service in the files.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ArgumentException"><paramref name="service"/> is empty.</exception>
    /// <exception cref="DockerException">The service has no container (<see cref="HttpStatusCode.NotFound"/>), for example because
    /// <see cref="ComposeOptions.Services"/> left it out. Or another start has replaced the project
    /// (<see cref="HttpStatusCode.Conflict"/>), or the engine refused or did not answer.</exception>
    public async Task<DockerContainer> GetContainerAsync(string service, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        var operation = $"find service '{service}' of {Label}";
        if (await IsReplacedAsync(_nameHolder, operation, cancellationToken).ConfigureAwait(false))
            throw DockerException.FailedTo(operation, "another start has replaced the project.", status: HttpStatusCode.Conflict);

        var filter = new ContainerFilter
        {
            Labels = { [ProjectLabel] = Name, [ServiceLabel] = service, ["com.docker.compose.oneoff"] = "False" },
        };
        var found = await _engine.ListContainersAsync(filter, cancellationToken).ConfigureAwait(false);
        // Their names end with a number, and web-2 comes before web-10.
        if (found.OrderBy(c => c.Name.Length).ThenBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault() is { } first)
            return await _engine.GetContainerAsync(first.Id, cancellationToken).ConfigureAwait(false);

        var others = await ListContainersAsync(cancellationToken).ConfigureAwait(false);
        var names = others.Count > 0 ? string.Join(", ", others.Select(c => c.Name)) : "no containers";
        throw new DockerException($"{Label} has no container of a service '{service}'. It has {names}.") { StatusCode = HttpStatusCode.NotFound };
    }

    /// <summary>Removes the containers with their anonymous volumes, then the networks, the named volumes with their data and the images
    /// that Docker Compose created for the project. What is already gone is no error.</summary>
    /// <remarks>What the files declare as <c>external</c> stays, and so do an image to which they give a name and what a service with
    /// <c>provider</c> has created outside of Docker. If a container cannot be removed, the other containers still are, but the
    /// networks, the volumes and the images stay. If another start with <see cref="ComposeOptions.ReplaceExisting"/> has replaced the
    /// project, nothing of this one is left, and that of the other start stays.</remarks>
    /// <param name="cancellationToken">Cancels the requests; what is removed by then stays removed.</param>
    /// <exception cref="DockerException">The engine refused, for example because another container still uses a network of the project,
    /// or did not answer. If several things cannot be removed, the message names every failure, and there is a status only if all have
    /// the same.</exception>
    public async Task RemoveAsync(CancellationToken cancellationToken = default)
    {
        if (_isGone)
            return;

        try
        {
            await RemovePartsAsync(await FindPartsAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            _isGone = true;
        }
        catch (DockerException) when (_isGone)
        {
            // Another call on this object has removed it, and then the connection was disposed.
        }
    }

    /// <summary>Removes the project as <see cref="RemoveAsync(CancellationToken)"/> does.</summary>
    /// <remarks>Never throws: a failure goes to <see cref="DockerEngineOptions.CleanupFailed"/>.</remarks>
    public ValueTask DisposeAsync() => _engine.CleanUpAsync(RemoveAsync);

    /// <summary>Takes the name for this start. The volume that does it belongs to the project and is removed with it.</summary>
    /// <returns>False if another start at the same time was faster. Everything with this name is then of that one.</returns>
    internal async Task<bool> TryTakeNameAsync(CancellationToken cancellationToken)
    {
        _nameHolder = await _engine.GetOrCreateVolumeAsync(NameHolder, composeProject: Name, cancellationToken).ConfigureAwait(false);
        return _nameHolder.IsCreator;
    }

    /// <summary>Whether another start has removed the project and taken its name. Everything with this name is then of that one. Never
    /// throws: false if the engine does not tell.</summary>
    internal async Task<bool> WasReplacedAsync()
    {
        try
        {
            return await IsReplacedAsync(_nameHolder, Removal, CancellationToken.None).ConfigureAwait(false);
        }
        catch (DockerException)
        {
            return false;
        }
    }

    /// <summary>Tells why containers of the project have failed, before their removal takes that away. Never throws.</summary>
    /// <returns>Lines for the end of a message, or an empty string if none has failed.</returns>
    internal async Task<string> ReportFailuresAsync()
    {
        var report = new StringBuilder();
        try
        {
            foreach (var found in await ListContainersAsync(CancellationToken.None).ConfigureAwait(false))
            {
                var container = new DockerContainer(_engine, found.Id, found.Name);
                var state = await container.GetStateAsync(CancellationToken.None).ConfigureAwait(false);
                // By a restart policy, after it has failed. Then there is no exit code, and the last run may not have written anything yet.
                var wasRestarted = state is { ExitCode: null, FinishedAt: not null };
                if (state.ExitCode > 0 || wasRestarted || state.Health == ContainerHealth.Unhealthy)
                    report.Append($"\nContainer '{container.Name}':").Append(await container.ReportAsync(ofAllRuns: wasRestarted).ConfigureAwait(false));
            }
        }
        catch (DockerException)
        {
            // The container is gone. Or the engine does not answer, and then the removal says so.
        }

        return report.ToString();
    }

    /// <summary>Removes what a start has created that has failed, was cancelled or is to be replaced.</summary>
    /// <remarks>Compose ends at the first error or is killed, but the engine goes on with what it was asked for, and the start of another
    /// run may be in the middle of it. So this first waits until nothing more comes. A volume that is removed too early would come back
    /// with a late container, and without the label by which it is found.</remarks>
    /// <param name="output">That of the command. An empty one if nobody knows it.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    internal async Task RemoveWhenSettledAsync(ComposeOutput output, CancellationToken cancellationToken)
    {
        var clock = _engine.Clock;
        var start = clock.GetTimestamp();
        var lastCame = start;
        var parts = await FindPartsAsync(cancellationToken).ConfigureAwait(false);
        while (MayMoreCome() && !await IsReplacedAsync(_nameHolder, Removal, cancellationToken).ConfigureAwait(false))
        {
            var known = parts;
            await Task.Delay(PollInterval, clock, cancellationToken).ConfigureAwait(false);
            parts = await FindPartsAsync(cancellationToken).ConfigureAwait(false);
            if (parts.HasMoreThan(known))
                lastCame = clock.GetTimestamp();
        }

        await RemovePartsAsync(parts, cancellationToken).ConfigureAwait(false);

        bool MayMoreCome()
        {
            var isContainerMissing = output.PendingContainers.Except(parts.Containers.Select(c => c.Name)).Any();
            var isNetworkMissing = output.PendingNetworks.Except(parts.Networks.Select(n => n.Name)).Any();
            return clock.GetElapsedTime(lastCame) < (isContainerMissing ? LongestPauseBeforeContainer : LongestPause)
                || (isNetworkMissing && clock.GetElapsedTime(start) < LongestQueue);
        }
    }

    // Removes what FindPartsAsync has found, unless another start has the name by now. Volumes and images are removed by their names, which
    // that one uses again, so this asks just before each removal.
    private async Task RemovePartsAsync(ComposeProjectParts parts, CancellationToken cancellationToken)
    {
        // As long as this start has none, that of the project which it replaces. One of the docker command has none, either.
        var nameHolder = _nameHolder ?? parts.Volumes.FirstOrDefault(v => v.Name == NameHolder) ?? _nobody;
        if (await IsReplacedAsync(nameHolder, Removal, cancellationToken).ConfigureAwait(false))
            return;

        // First, because the engine keeps everything else as long as a container uses it.
        await DockerEngine.RemoveAllAsync(
            "containers", [.. parts.Containers.Select(c => c.RemoveAsync(cancellationToken))], cancellationToken).ConfigureAwait(false);
        // That takes its time, and another start waits for the same containers.
        if (await IsReplacedAsync(nameHolder, Removal, cancellationToken).ConfigureAwait(false))
            return;

        await DockerEngine.RemoveAllAsync(
            "networks, volumes and images",
            [
                .. parts.Networks.Select(n => n.RemoveAsync(cancellationToken)),
                .. parts.Volumes.Where(v => v.Name != NameHolder).Select(v => v.RemoveAsync(cancellationToken)),
                .. parts.Images.Select(RemoveImageAsync),
            ],
            cancellationToken).ConfigureAwait(false);
        // Last, because it tells whose the rest is.
        if (nameHolder is not null)
            await nameHolder.RemoveOwnAsync(cancellationToken).ConfigureAwait(false);

        Task RemoveImageAsync(string image) => _engine.Client.SendAsync(
            new EngineRequest(HttpMethod.Delete, $"images/{image}", $"remove image '{image}'") { AlsoAccepted = [HttpStatusCode.NotFound] },
            cancellationToken);
    }

    /// <summary>Finds what the engine has of the project, by the label that Compose gives to everything that it creates.</summary>
    internal async Task<ComposeProjectParts> FindPartsAsync(CancellationToken cancellationToken)
    {
        var filter = Uri.EscapeDataString($$"""{"label":["{{ProjectLabel}}={{Name}}"]}""");
        var containers = await ListAsync("containers", "containers/json?all=true&", ContainerJsonContext.Default.ContainerListItemArray)
            .ConfigureAwait(false);
        var networks = await ListAsync("networks", "networks?", NetworkJsonContext.Default.NetworkIdentityArray).ConfigureAwait(false);
        var volumes = await ListAsync("volumes", "volumes?", ComposeJsonContext.Default.VolumeList).ConfigureAwait(false);
        var images = await ListAsync("images", "images/json?", ComposeJsonContext.Default.ImageListItemArray).ConfigureAwait(false);
        return new ComposeProjectParts(
            [.. containers.Select(c => c.ToSummary()).Select(c => new DockerContainer(_engine, c.Id, c.Name))],
            [.. networks.Select(n => new DockerNetwork(_engine, n.Id, n.Name!, isCreator: false))],
            [.. (volumes.Volumes ?? []).Select(v => new DockerVolume(_engine, v, isCreator: false))],
            [.. images.SelectMany(GetNamesByCompose)]);

        Task<T> ListAsync<T>(string kind, string path, JsonTypeInfo<T> answerType) => _engine.Client.SendAsync(
            new EngineRequest(HttpMethod.Get, $"{path}filters={filter}", $"list the {kind} of {Label}"),
            answerType,
            cancellationToken);
    }

    private static async Task<bool> IsReplacedAsync(DockerVolume? nameHolder, string operation, CancellationToken cancellationToken) =>
        nameHolder is not null && await nameHolder.IsReplacedAsync(operation, cancellationToken).ConfigureAwait(false);

    private Task<IReadOnlyList<ContainerSummary>> ListContainersAsync(CancellationToken cancellationToken) =>
        _engine.ListContainersAsync(new ContainerFilter { Labels = { [ProjectLabel] = Name } }, cancellationToken);

    // Further names of an image are from the files. With COMPOSE_COMPATIBILITY there is an underscore between the two parts.
    private IEnumerable<string> GetNamesByCompose(ImageListItem image)
    {
        var service = image.Labels?.GetValueOrDefault(ServiceLabel);
        return (image.RepoTags ?? []).Where(t => t == $"{Name}-{service}:latest" || t == $"{Name}_{service}:latest");
    }
}
