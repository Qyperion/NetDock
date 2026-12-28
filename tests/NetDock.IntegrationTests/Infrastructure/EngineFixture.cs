using NetDock.IntegrationTests.Infrastructure;

[assembly: AssemblyFixture<EngineFixture>]

namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>The connection that all tests share. Without Docker they are skipped, or fail when <c>REQUIRE_DOCKER</c>
/// is 1.</summary>
public sealed class EngineFixture : IAsyncLifetime
{
    private DockerEngine? _engine;
    private string _reason = "";

    /// <summary>The connected engine. Skips the test when there is none.</summary>
    public DockerEngine Engine
    {
        get
        {
            Assert.SkipWhen(_engine is null, _reason);
            return _engine;
        }
    }

    public async ValueTask InitializeAsync()
    {
        try
        {
            _engine = await DockerEngine.ConnectAsync();
        }
        catch (DockerException exception) when (Environment.GetEnvironmentVariable("REQUIRE_DOCKER") != "1")
        {
            _reason = $"Docker is not available. {exception.Message}";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_engine is null)
            return;

        await RemoveLeftoversAsync("container", ["--all"], ["--force", "--volumes"]);
        // The library gives networks and volumes no label of the run, so the unique names tell which are of this one.
        await RemoveLeftoversAsync("network", ["--filter", $"name=test-{TestRun.Id}-"], [], byLabel: false);
        await RemoveLeftoversAsync("volume", ["--filter", $"name=test-{TestRun.Id}-"], [], byLabel: false);
        // Compose files give the label to theirs.
        await RemoveLeftoversAsync("network", [], []);
        await RemoveLeftoversAsync("volume", [], []);
        await RemoveLeftoversAsync("image", ["--all"], ["--force"]);
        await _engine.DisposeAsync();
    }

    private static async Task RemoveLeftoversAsync(string kind, string[] listOptions, string[] removeOptions, bool byLabel = true)
    {
        string[] label = byLabel ? ["--filter", $"label={TestRun.Label}"] : [];
        var list = await DockerCommand.RunAsync([kind, "ls", "--quiet", .. label, .. listOptions]);
        var ids = list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        if (kind == "network")
            await LeftoverNetworks.RemoveAsync(ids);
        else if (ids.Length > 0)
            await DockerCommand.RunAsync([kind, "rm", .. removeOptions, .. ids]);
    }
}
