using NetDock.Containers;
using NetDock.Engine;
using NetDock.Images;

using System.Collections.Concurrent;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetDock;

public sealed partial class DockerEngine
{
    // As many characters of an id as docker ps shows.
    private const int ShortIdLength = 12;

    private static readonly TimeSpan CreationPause = TimeSpan.FromMilliseconds(100);

    // By the id of the container, because several objects can stand for one, and each of them may see only a part of its runs.
    private readonly ConcurrentDictionary<string, ChosenPorts> _ports = [];

    /// <summary>Creates a container and leaves it stopped until <see cref="DockerContainer.StartAsync"/>.</summary>
    /// <remarks>Disposing the result removes the container. An image that the engine does not have is pulled first, unless
    /// <see cref="ContainerOptions.PullPolicy"/> forbids it. Containers that are created at the same time share one pull. When
    /// the engine warns that it ignores an option, the warning goes to <see cref="DockerEngineOptions.Log"/>.</remarks>
    /// <param name="options">What to create. The same options may serve several containers.</param>
    /// <param name="cancellationToken">Cancels the request. A container that the engine is creating at that moment
    /// stays.</param>
    /// <exception cref="ArgumentException">An option can never work, for example a malformed name, a port outside 1–65535 or
    /// a label with <c>=</c> in its key. The message names the option. Nothing was sent to the engine.</exception>
    /// <exception cref="DockerException">
    /// <para>The engine refused or did not answer. The status is <see cref="HttpStatusCode.Conflict"/> for a taken name and
    /// <see cref="HttpStatusCode.BadRequest"/> for a <see cref="BindMount.HostPath"/> that does not exist.</para>
    /// <para>Or the image could not be pulled, for example because its name is wrong, and then there is no status. A missing image
    /// that is not pulled has the status <see cref="HttpStatusCode.NotFound"/>: with <see cref="PullPolicy.Never"/>, or with
    /// <see cref="PullPolicy.Missing"/> when <see cref="ContainerOptions.Image"/> is an id that begins with <c>sha256:</c>.</para>
    /// </exception>
    public async Task<DockerContainer> CreateContainerAsync(ContainerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ContainerOptionsValidator.Validate(options, Endpoint.IsOnThisMachine);
        var request = Describe(options, ContainerCreateBody.Write(options));
        if (options.PullPolicy == PullPolicy.Always)
            await _pullAsync(options.Image, cancellationToken).ConfigureAwait(false);

        CreatedContainer created;
        try
        {
            created = await CreateOrPullAsync(request, options, cancellationToken).ConfigureAwait(false);
        }
        catch (DockerException exception) when (
            exception.StatusCode == HttpStatusCode.Conflict && options is { ReplaceExisting: true, Name: { } taken })
        {
            await FreeNameAsync(taken, cancellationToken).ConfigureAwait(false);
            created = await CreateOrPullAsync(request, options, cancellationToken).ConfigureAwait(false);
        }

        var name = options.Name ?? await GetChosenNameAsync(created.Id, cancellationToken).ConfigureAwait(false);
        LogWarnings(name, created);
        return new DockerContainer(this, created.Id, name, options.Name is null ? options.Image : null, isCreator: true);
    }

    /// <summary>Finds the container that an earlier call has created with the same options, or creates it as
    /// <see cref="CreateContainerAsync"/> does. So a server that starts slowly can stay from one test run to the next.</summary>
    /// <remarks>
    /// <para>The container has to have the <see cref="ContainerOptions.Name"/>, all other settings of the options, also those of
    /// <see cref="ContainerOptions.ConfigureRequest"/>, and the image that <see cref="ContainerOptions.Image"/> leads to now. If
    /// something differs, the call fails and says what. With <see cref="ContainerOptions.ReplaceExisting"/> it instead removes the
    /// container and its data, except for named volumes, and creates a new one. <see cref="DockerEngineOptions.Log"/> gets the
    /// reason.</para>
    /// <para>Disposing the result removes nothing, not even a container that this call has created: others may use it, and the next run
    /// is to find it. <see cref="DockerContainer.RemoveAsync"/> removes it.</para>
    /// <para>The container may run already, and it has the files of its earlier runs. Call <see cref="DockerContainer.StartAsync"/> in
    /// any case. Only one that somebody has paused needs <see cref="DockerContainer.UnpauseAsync"/> instead.</para>
    /// <para>Calls with the same options at the same time get the same container, also when they come from several processes. One with
    /// other options and <see cref="ContainerOptions.ReplaceExisting"/> takes it away from them.</para>
    /// </remarks>
    /// <param name="options">What to find or to create. Needs a <see cref="ContainerOptions.Name"/>.</param>
    /// <param name="cancellationToken">Cancels the requests, and as with <see cref="CreateContainerAsync"/> the container can stay
    /// behind.</param>
    /// <returns>The container, running or not.</returns>
    /// <exception cref="ArgumentException">An option can never work, or <see cref="ContainerOptions.Name"/> is null. The message names
    /// the option.</exception>
    /// <exception cref="DockerException">A container with this name exists, but it has other settings or another image, its network was
    /// removed, or this method has not created it (<see cref="HttpStatusCode.Conflict"/>). Or <see cref="CreateContainerAsync"/> would
    /// throw.</exception>
    public async Task<DockerContainer> GetOrCreateContainerAsync(ContainerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ContainerOptionsValidator.Validate(options, Endpoint.IsOnThisMachine);
        var name = options.Name
            ?? throw OptionCheck.Invalid<ContainerOptions>(nameof(options.Name), "is null, but the name is what finds the container again");
        // Read again, because ConfigureRequest may have set values of any type in place of nodes.
        var body = JsonNode.Parse(ContainerCreateBody.Write(options).ToJsonString())!.AsObject();
        var settings = SettingsLabel.AddTo(body);
        var request = Describe(options, body);
        if (options.PullPolicy == PullPolicy.Always)
            await _pullAsync(options.Image, cancellationToken).ConfigureAwait(false);

        long? takenSince = null;
        while (true)
        {
            DockerException refusal;
            try
            {
                var created = await CreateOrPullAsync(request, options, cancellationToken).ConfigureAwait(false);
                LogWarnings(name, created);
                return new DockerContainer(this, created.Id, name);
            }
            catch (DockerException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
            {
                refusal = exception;
            }

            takenSince ??= Clock.GetTimestamp();
            var isTimeUp = Options.RequestTimeout != Timeout.InfiniteTimeSpan && Clock.GetElapsedTime(takenSince.Value) >= Options.RequestTimeout;
            var (existing, date) = await FindByNameAsync(name, cancellationToken).ConfigureAwait(false);
            if (existing is null)
            {
                // Somebody is just creating it: the engine gives the name away first and shows the container when it is complete.
                if (isTimeUp || !refusal.Message.Contains("is already in use by container", StringComparison.Ordinal))
                    ExceptionDispatchInfo.Throw(refusal);

                await Task.Delay(CreationPause, Clock, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var container = new DockerContainer(this, existing.Id, name);
            var isLost = existing.State.Status is ContainerStatus.Removing or ContainerStatus.Dead;
            var difference = isLost
                ? "it cannot run again"
                : await FindDifferenceAsync(existing, body, settings, cancellationToken).ConfigureAwait(false);
            if (difference is null)
            {
                container.HideEarlierPorts(existing, date);
                return container;
            }

            if (!isLost && !options.ReplaceExisting)
                throw DockerException.FailedTo(
                    request.Operation,
                    $"there is one with this name, but {difference}. {nameof(ContainerOptions)}.{nameof(options.ReplaceExisting)} removes it and "
                    + "its data, except for named volumes, and creates a new one.",
                    status: HttpStatusCode.Conflict);

            // Somebody with other options may do the same all the time.
            if (isTimeUp)
                ExceptionDispatchInfo.Throw(refusal);

            Options.Log?.Invoke($"Container '{name}' is replaced: {difference}.");
            await container.RemoveAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Finds a container that already exists, running or not, whoever created it.</summary>
    /// <remarks>Disposing the result leaves the container as it is. <see cref="DockerContainer.RemoveAsync"/> removes it.</remarks>
    /// <param name="idOrName">The name or the id, for example of a <see cref="ContainerSummary"/>. Of an id the first 12 characters
    /// are enough, as <c>docker ps</c> shows them.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The container with its full id and its name.</returns>
    /// <exception cref="ArgumentException"><paramref name="idOrName"/> is empty or does not begin with a letter or a
    /// digit.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer. The status is <see cref="HttpStatusCode.NotFound"/>
    /// if there is no such container.</exception>
    public async Task<DockerContainer> GetContainerAsync(string idOrName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idOrName);
        // Such a value could lead to another address, for example "." to the list of all containers.
        if (!char.IsAsciiLetterOrDigit(idOrName[0]))
            throw new ArgumentException($"'{idOrName}' is no name or id of a container: both begin with a letter or a digit.", nameof(idOrName));

        // The engine takes a name that nobody has for the beginning of an id. So "db" could lead to the container of somebody else.
        var mayBeTooShort = idOrName.Length < ShortIdLength;
        var operation = $"find container '{idOrName}'";
        ContainerInspection inspection;
        DateTimeOffset? date;
        try
        {
            (inspection, date) = await Client.SendWithDateAsync(
                new EngineRequest(HttpMethod.Get, $"containers/{Uri.EscapeDataString(idOrName)}/json", operation),
                ContainerJsonContext.Default.ContainerInspection,
                cancellationToken).ConfigureAwait(false);
        }
        catch (DockerException exception) when (
            mayBeTooShort && exception.Message.Contains("multiple IDs found", StringComparison.OrdinalIgnoreCase))
        {
            throw DockerException.FailedTo(operation, $"No such container: {idOrName}", exception, HttpStatusCode.NotFound);
        }

        var name = inspection.Name.TrimStart('/');
        if (mayBeTooShort && idOrName != name && idOrName != inspection.Id && inspection.Id.StartsWith(idOrName, StringComparison.Ordinal))
            throw DockerException.FailedTo(
                operation,
                $"No such container: {idOrName}. The id of container '{name}' begins with it, but the beginning of an id needs at least "
                + $"{ShortIdLength} characters.",
                status: HttpStatusCode.NotFound);

        var container = new DockerContainer(this, inspection.Id, name);
        // Takes note of the ports of this run, so that after a start by the caller the new ones count at once.
        container.HideEarlierPorts(inspection, date);
        return container;
    }

    /// <summary>Lists containers of the engine, running or not, whoever created them.</summary>
    /// <param name="filter">Which ones; null or an empty filter for all.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ArgumentException"><see cref="ContainerFilter.Network"/> is empty, or <see cref="ContainerFilter.Labels"/>
    /// has an empty key, one with <c>=</c> in it or one without a value.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public async Task<IReadOnlyList<ContainerSummary>> ListContainersAsync(
        ContainerFilter? filter = null, CancellationToken cancellationToken = default)
    {
        filter ??= new ContainerFilter();
        filter.Validate(nameof(filter));
        var found = await FindContainersAsync(filter.ToEngineFilters(), cancellationToken).ConfigureAwait(false);
        return [.. found.Where(filter.Matches).Select(c => c.ToSummary())];
    }

    /// <summary>Removes the containers that match, running or not, together with their anonymous volumes.</summary>
    /// <remarks>If some cannot be removed, the others still are before this method throws.</remarks>
    /// <param name="filter">Which ones. An empty filter is refused: it would remove every container of the engine.</param>
    /// <param name="cancellationToken">Cancels the requests; what is removed by then stays removed.</param>
    /// <returns>How many containers were removed, without those that somebody else removed at the same time.</returns>
    /// <exception cref="ArgumentException">The filter names neither a network nor a label, the name of the network is empty, or a
    /// label has an empty key, one with <c>=</c> in it or no value.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer. If several containers cannot be removed, the message
    /// names every failure, and there is a status only if all have the same.</exception>
    public async Task<int> RemoveContainersAsync(ContainerFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.IsEmpty)
            throw new ArgumentException(
                "The filter names neither a network nor a label, so it would remove every container of the engine.", nameof(filter));

        var containers = await ListContainersAsync(filter, cancellationToken).ConfigureAwait(false);
        var removals = containers.Select(c => new DockerContainer(this, c.Id, c.Name).RemoveUntilGoneAsync(cancellationToken)).ToArray();
        await RemoveAllAsync("containers", removals, cancellationToken).ConfigureAwait(false);
        return removals.Count(r => r.Result);
    }

    /// <summary>What this connection knows about the ports of a container.</summary>
    internal ChosenPorts GetPorts(string containerId) => _ports.GetOrAdd(containerId, _ => new ChosenPorts(Clock));

    /// <summary>Forgets a container that is gone.</summary>
    internal void ForgetPorts(string containerId) => _ports.TryRemove(containerId, out _);

    private static EngineRequest Describe(ContainerOptions options, JsonObject body) => new(
        HttpMethod.Post,
        options.Name is null ? "containers/create" : $"containers/create?name={options.Name}",
        options.Name is null ? $"create a container of image '{options.Image}'" : $"create container '{options.Name}'")
    {
        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    private void LogWarnings(string name, CreatedContainer created)
    {
        foreach (var warning in created.Warnings ?? [])
            Options.Log?.Invoke($"Docker warns about container '{name}': {warning}");
    }

    private async Task<(ContainerInspection? Inspection, DateTimeOffset? Date)> FindByNameAsync(string name, CancellationToken cancellationToken)
    {
        if (await FindIdAsync(name, cancellationToken).ConfigureAwait(false) is not { } id)
            return default;

        try
        {
            return await Client.SendWithDateAsync(
                new EngineRequest(HttpMethod.Get, $"containers/{id}/json", $"find container '{name}'"),
                ContainerJsonContext.Default.ContainerInspection,
                cancellationToken).ConfigureAwait(false);
        }
        catch (DockerException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return default;
        }
    }

    // Null if the container is what the request would create.
    private async Task<string?> FindDifferenceAsync(
        ContainerInspection existing, JsonObject body, string settings, CancellationToken cancellationToken)
    {
        if (SettingsLabel.Compare(existing.Config?.Labels?.GetValueOrDefault(SettingsLabel.Key), settings) is not { } parts)
            return $"it was not created by {nameof(GetOrCreateContainerAsync)}, so its settings are unknown";

        var differences = new List<string>();
        if (parts.Count > 0)
            differences.Add($"it was created with other settings: {string.Join(", ", parts)}");

        var name = (string?)body["Image"];
        var image = await Client.SendAsync(
            new EngineRequest(HttpMethod.Get, $"images/{name}/json", $"find image '{name}'") { AlsoAccepted = [HttpStatusCode.NotFound] },
            ImageJsonContext.Default.ImageDescription,
            cancellationToken).ConfigureAwait(false);
        if (image.Id is not null && image.Id != existing.Image)
            differences.Add($"its image is not the one that '{name}' is now");

        // From the first start on a container knows its networks by their ids, so not even a new one with the same name helps. Only the
        // networks that every engine has come back under another id.
        if (existing is { State.Status: ContainerStatus.Created or ContainerStatus.Exited, NetworkSettings.Networks: { } networks })
        {
            foreach (var (network, joined) in networks.Where(n => n.Key is not ("bridge" or "host" or "none") && n.Value.NetworkID is { Length: > 0 }))
            {
                var status = await Client.SendAsync(
                    new EngineRequest(HttpMethod.Get, $"networks/{joined.NetworkID}", $"find network '{network}'")
                    {
                        AlsoAccepted = [HttpStatusCode.NotFound],
                    },
                    cancellationToken).ConfigureAwait(false);
                if (status == HttpStatusCode.NotFound)
                    differences.Add($"its network '{network}' was removed, so it cannot start again");
            }
        }

        return differences.Count > 0 ? string.Join(", and ", differences) : null;
    }

    private async Task<CreatedContainer> CreateOrPullAsync(EngineRequest request, ContainerOptions options, CancellationToken cancellationToken)
    {
        try
        {
            return await CreateAsync().ConfigureAwait(false);
        }
        catch (DockerException refusal) when (
            refusal.StatusCode == HttpStatusCode.NotFound
            && options.PullPolicy == PullPolicy.Missing
            // No registry finds an image by its id, and what it says would hide the reason.
            && !options.Image.StartsWith("sha256:", StringComparison.Ordinal))
        {
            try
            {
                await _pullAsync(options.Image, cancellationToken).ConfigureAwait(false);
            }
            catch (DockerException exception)
            {
                // Something else can be missing, for example a volume plugin, and only the engine tells what.
                throw new DockerException($"{refusal.Message.TrimEnd('.')}. Then {exception.Message}", exception);
            }

            return await CreateAsync().ConfigureAwait(false);
        }

        Task<CreatedContainer> CreateAsync() => Client.SendAsync(request, ContainerJsonContext.Default.CreatedContainer, cancellationToken);
    }

    // Removes the container that has this name, if there still is one. It has to be found first: the engine takes a name that
    // is free by now for the beginning of an id, so a removal by name could hit another container.
    private async Task FreeNameAsync(string name, CancellationToken cancellationToken)
    {
        if (await FindIdAsync(name, cancellationToken).ConfigureAwait(false) is { } id)
            await new DockerContainer(this, id, name).RemoveAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> FindIdAsync(string name, CancellationToken cancellationToken)
    {
        var found = await FindContainersAsync(new Dictionary<string, string[]> { ["name"] = [name] }, cancellationToken).ConfigureAwait(false);

        // The engine also finds names that only contain this one.
        return found.Select(c => c.ToSummary()).FirstOrDefault(c => c.Name == name)?.Id;
    }

    private Task<ContainerListItem[]> FindContainersAsync(Dictionary<string, string[]> filters, CancellationToken cancellationToken)
    {
        var query = Uri.EscapeDataString(JsonSerializer.Serialize(filters, ContainerJsonContext.Default.DictionaryStringStringArray));
        return Client.SendAsync(
            new EngineRequest(HttpMethod.Get, $"containers/json?all=true&filters={query}", "list containers"),
            ContainerJsonContext.Default.ContainerListItemArray,
            cancellationToken);
    }

    private async Task<string> GetChosenNameAsync(string id, CancellationToken cancellationToken)
    {
        var container = new DockerContainer(this, id, id, isCreator: true);
        try
        {
            var inspection = await container.InspectAsync(cancellationToken).ConfigureAwait(false);
            return inspection.Name.TrimStart('/');
        }
        catch
        {
            // Nobody else knows this container.
            await container.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
