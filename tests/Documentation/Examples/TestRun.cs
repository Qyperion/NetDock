// snippet: GettingStarted.TestRun
using NetDock;
using NetDock.Containers;
// endsnippet

namespace Documentation.Examples;

// snippet: GettingStarted.TestRun
public static class TestRun
{
    private static readonly Lazy<Task<Dictionary<string, string>>> Labels = new(RemoveLeftoversAsync);

    public static Task<Dictionary<string, string>> GetLabelsAsync() => Labels.Value;

    private static async Task<Dictionary<string, string>> RemoveLeftoversAsync()
    {
        // The directory tells the runs of two checkouts on one machine apart.
        var labels = new Dictionary<string, string> { ["orders-tests"] = AppContext.BaseDirectory };
        await using var docker = await DockerEngine.ConnectAsync();
        await docker.RemoveContainersAsync(new ContainerFilter { Labels = labels });
        return labels;
    }
}
// endsnippet
