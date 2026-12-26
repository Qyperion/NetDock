namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>A name for one network. Networks of the library have no label of the run, so disposing the name removes what a
/// failed test leaves behind.</summary>
internal sealed class NetworkName(string? value = null) : IAsyncDisposable
{
    public string Value { get; } = value ?? TestRun.UniqueName("network");

    /// <summary>Creates a network with this name.</summary>
    /// <param name="options">The options of <c>docker network create</c>.</param>
    /// <returns>Its full id.</returns>
    public Task<string> CreateAsync(params string[] options) =>
        DockerCommand.RunAsync(["network", "create", "--label", TestRun.Label, .. options, Value]);

    /// <returns>The full ids of all networks with exactly this name, one in a line.</returns>
    public Task<string> FindAsync() => DockerCommand.RunAsync("network", "ls", "--quiet", "--no-trunc", "--filter", $"name=^{Value}$");

    public async ValueTask DisposeAsync() => await DockerCommand.RunAsync("network", "rm", "--force", Value);
}
