using System.Collections.Concurrent;

namespace NetDock.Compose;

/// <summary>What the output of <c>docker compose up</c> tells the library.</summary>
internal sealed class ComposeOutput
{
    private readonly ConcurrentQueue<string> _warnings = [];
    private readonly ConcurrentDictionary<string, string> _networks = [];
    private readonly ConcurrentDictionary<string, string> _containers = [];

    /// <summary>For example that a variable is not set or that a volume belongs to another project. Compose goes on all the
    /// same.</summary>
    public IEnumerable<string> Warnings => _warnings;

    /// <summary>The networks that the engine was still creating when the command ended.</summary>
    public IEnumerable<string> PendingNetworks => FindPending(_networks);

    /// <summary>The same for containers. The engine gives up some of them, because nobody waits for its answer any more.</summary>
    public IEnumerable<string> PendingContainers => FindPending(_containers);

    /// <summary>Takes note of a line. Safe to use from several threads.</summary>
    public void Add(string line)
    {
        // The last one is about a variable that the library itself sets.
        if (line.StartsWith("time=", StringComparison.Ordinal)
            && line.Contains(" level=warning ", StringComparison.Ordinal)
            && !line.Contains("COMPOSE_BAKE", StringComparison.Ordinal))
            _warnings.Enqueue(line);

        if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [("Network" or "Container") and var kind, var name, var status, ..])
            (kind == "Network" ? _networks : _containers)[name] = status;
    }

    private static IEnumerable<string> FindPending(ConcurrentDictionary<string, string> statuses) =>
        statuses.Where(s => s.Value == "Creating").Select(s => s.Key);
}
