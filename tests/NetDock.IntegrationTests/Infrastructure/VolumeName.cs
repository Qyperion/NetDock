namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>A name for one volume. Volumes of the library have no label of the run, so disposing the name removes what a
/// failed test leaves behind.</summary>
internal sealed class VolumeName : IAsyncDisposable
{
    public string Value { get; } = TestRun.UniqueName("volume");

    /// <summary>Creates a volume with this name.</summary>
    public Task CreateAsync() => DockerCommand.RunAsync("volume", "create", "--label", TestRun.Label, Value);

    /// <returns>The name, if there is a volume that has it.</returns>
    public Task<string> FindAsync() => DockerCommand.RunAsync("volume", "ls", "--quiet", "--filter", $"name=^{Value}$");

    public async ValueTask DisposeAsync() => await DockerCommand.RunAsync("volume", "rm", "--force", Value);
}
