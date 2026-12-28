namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>Removes networks that are left at the end of a test or of the run.</summary>
internal static class LeftoverNetworks
{
    // When several containers of a network stop at the same time, an older engine can take it for a network in use until the engine
    // starts again. Up to 28.0 it loses count of them, and later it remembers one that is gone: https://github.com/moby/moby/pull/54281.
    private static readonly Version FirstWithoutStuckNetworks = new(29, 10, 1);

    /// <returns>The networks that the engine can no longer remove although no container uses them. Any other failure is an
    /// exception.</returns>
    public static async Task<string[]> RemoveAsync(IEnumerable<string> networks)
    {
        var stuck = new List<string>();
        foreach (var network in networks)
        {
            var (exitCode, _, error) = await DockerCommand.TryRunAsync("network", "rm", network);
            if (exitCode == 0)
                continue;

            var isStuck = error.Contains("has active endpoints", StringComparison.Ordinal)
                && await GetEngineVersionAsync() < FirstWithoutStuckNetworks
                && (await DockerCommand.RunAsync("ps", "--all", "--quiet", "--filter", $"network={network}")).Length == 0;
            Assert.True(isStuck, $"'docker network rm {network}' ended with {exitCode}: {error}");
            stuck.Add(network);
        }

        return [.. stuck];
    }

    private static async Task<Version> GetEngineVersionAsync()
    {
        var version = await DockerCommand.RunAsync("version", "--format", "{{.Server.Version}}");
        return Version.Parse(version.Split('-', '+')[0]);
    }
}
