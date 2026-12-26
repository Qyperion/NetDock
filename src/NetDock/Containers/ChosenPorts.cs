namespace NetDock.Containers;

/// <summary>Tells the host ports of this run from those of earlier runs. For a few seconds after a quick restart Docker Desktop may
/// still report the old ports, and they may even answer.</summary>
internal sealed class ChosenPorts(TimeProvider clock)
{
    /// <summary>After this time the ports of an ended run are no longer reported; four seconds was the longest seen on a machine
    /// that can keep up. Until then a port that may be an old one does not count.</summary>
    public static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(10);

    /// <summary>The same for a port that was one of an earlier run. With far too much to do Docker Desktop has named one for 13
    /// seconds. Only by chance is it also one of this run, so the longer wait costs nothing.</summary>
    public static readonly TimeSpan LongestDelayOfKnownPort = TimeSpan.FromSeconds(30);

    private readonly Lock _sync = new();
    private readonly Dictionary<string, string[]> _ofThisRun = [];

    // With the time when their run ended.
    private readonly Dictionary<string, long> _ofEarlierRuns = [];
    private DateTimeOffset _startedAt;
    private DateTimeOffset _finishedAt;
    private long _endSeenAt;

    // Container ports, such as 80/tcp, whose host port in the previous run is known.
    private string[] _known = [];

    /// <summary>Takes note of this run and its ports.</summary>
    /// <param name="inspection">What the engine answered.</param>
    /// <param name="date">When it did, by its own clock. Null if that is unknown.</param>
    /// <returns>The inspection with the ports that are or may be of earlier runs in
    /// <see cref="ContainerInspection.UncertainPorts"/>, as if they were not open yet.</returns>
    public ContainerInspection HideEarlierPorts(ContainerInspection inspection, DateTimeOffset? date)
    {
        lock (_sync)
        {
            var state = inspection.State;
            if (state.StartedAt > _startedAt)
                BeginRun(inspection);

            if (state.FinishedAt > _finishedAt)
            {
                _finishedAt = state.FinishedAt;
                _endSeenAt = clock.GetTimestamp();
            }

            // The engine has its own clock, so its times are compared only with each other. The date is cut to whole seconds,
            // so it never shows more time than has passed. A late answer about an earlier run proves nothing.
            var isForgotten = clock.GetElapsedTime(_endSeenAt) >= LongestDelay
                || (state.StartedAt == _startedAt
                    && (state.StartedAt - state.FinishedAt >= LongestDelay || date - state.FinishedAt >= LongestDelay));

            var open = new Dictionary<string, IReadOnlyList<ContainerInspection.OpenPort>?>();
            var uncertain = new List<string>();
            foreach (var (portKey, named) in inspection.NetworkSettings.Ports ?? open)
            {
                var bindings = inspection.CountBindings(portKey);
                // With far too much to do Docker Desktop goes on naming the old port beside the new one.
                var others = named?.Where(p => inspection.IsGiven(portKey, p.HostPort) || !_ofEarlierRuns.ContainsKey(p.HostPort)).ToArray();
                var hostPorts = others?.Length >= Math.Max(bindings, 1) ? others : named;
                // Several bindings of one port open one after the other.
                var isIncomplete = hostPorts?.Count < bindings;
                var chosen = hostPorts?.Select(p => p.HostPort).Where(p => !inspection.IsGiven(portKey, p)).ToArray() ?? [];
                if ((!isForgotten && (isIncomplete || (chosen.Length > 0 && !_known.Contains(portKey)))) || chosen.Any(IsOfEarlierRun))
                {
                    if (hostPorts is { Count: > 0 })
                        uncertain.Add(portKey);

                    continue;
                }

                open.Add(portKey, hostPorts);
                if (chosen.Length > 0)
                    _ofThisRun[portKey] = chosen;
            }

            return inspection with { NetworkSettings = inspection.NetworkSettings with { Ports = open }, UncertainPorts = uncertain };
        }
    }

    private void BeginRun(ContainerInspection inspection)
    {
        // Is this the run right after the last one seen? Only if the end of that run was seen and is the last end. The RestartCount
        // of the engine proves nothing: it begins at zero again when somebody else than the restart policy starts the container.
        var isNext = _finishedAt > _startedAt && inspection.State.FinishedAt == _finishedAt;

        // A short run can end before Docker Desktop reports its ports, so only those that were reported are known.
        _known = isNext ? [.. _ofThisRun.Keys] : [];
        foreach (var port in _ofThisRun.Values.SelectMany(p => p))
            _ofEarlierRuns[port] = isNext ? _endSeenAt : clock.GetTimestamp();

        _ofThisRun.Clear();
        _startedAt = inspection.State.StartedAt;
    }

    private bool IsOfEarlierRun(string hostPort) =>
        _ofEarlierRuns.TryGetValue(hostPort, out var endedAt) && clock.GetElapsedTime(endedAt) < LongestDelayOfKnownPort;
}
