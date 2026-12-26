namespace NetDock.Containers;

/// <summary>Selects containers. A container matches when it meets every condition that is set.</summary>
/// <remarks>Filters compare their <see cref="Labels"/> by reference, and a copy made with <c>with</c> gets a dictionary of its
/// own, so it does not equal the original.</remarks>
public sealed record ContainerFilter
{
    /// <summary>The name of a network to which the container belongs. Null stands for every network, an empty name is
    /// refused.</summary>
    public string? Network { get; init; }

    /// <summary>Labels that the container has, each with exactly this value.</summary>
    public IDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether every container matches.</summary>
    internal bool IsEmpty => Network is null && Labels.Count == 0;

    /// <param name="parameter">The parameter with which the caller gave the filter.</param>
    /// <exception cref="ArgumentException">No container can meet a condition.</exception>
    internal void Validate(string parameter)
    {
        OptionCheck.ThrowIfBlank<ContainerFilter>(Network, nameof(Network), parameter);
        OptionCheck.ThrowIfInvalid<ContainerFilter>(Labels, nameof(Labels), parameter);
    }

    /// <returns>The conditions as the engine takes them. Its answer has to go through <see cref="Matches"/>.</returns>
    internal Dictionary<string, string[]> ToEngineFilters()
    {
        var filters = new Dictionary<string, string[]>();
        if (Network is not null)
            filters["network"] = [Network];

        if (Labels.Count > 0)
            filters["label"] = [.. Labels.Select(l => $"{l.Key}={l.Value}")];

        return filters;
    }

    /// <summary>Leaves out the containers of other networks: the engine also takes the beginning of a network id for the
    /// name.</summary>
    internal bool Matches(ContainerListItem container) =>
        Network is null || container.NetworkSettings?.Networks?.ContainsKey(Network) == true;

    // For "with". The generated constructor would share the dictionaries, so a change of the copy would change the original.
    private ContainerFilter(ContainerFilter original)
    {
        Network = original.Network;
        Labels = new Dictionary<string, string>(original.Labels);
    }
}
