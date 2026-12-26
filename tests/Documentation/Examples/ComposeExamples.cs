using NetDock;
using NetDock.Compose;

namespace Documentation.Examples;

internal static class ComposeExamples
{
    internal static async Task StartAsync(DockerEngine docker, string repository, string password)
    {
        // snippet: Compose.Start
        await using var orders = await docker.StartComposeProjectAsync(new ComposeOptions
        {
            Files = [Path.Combine(repository, "compose.yaml"), Path.Combine(repository, "compose.tests.yaml")],
            SecretEnvironment = { ["DB_PASSWORD"] = password },
        });

        var api = await orders.GetContainerAsync("api");
        var endpoint = await api.WaitForHttpAsync(8080, "/health");
        // endsnippet
    }

    internal static async Task ReplaceExistingAsync(DockerEngine docker, string composeFile)
    {
        // snippet: Compose.ReplaceExisting
        await using var orders = await docker.StartComposeProjectAsync(new ComposeOptions
        {
            Files = [composeFile],
            ProjectName = "orders-tests",
            ReplaceExisting = true,
        });
        // endsnippet
    }
}
