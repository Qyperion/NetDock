using NetDock;
using NetDock.Containers;
using NetDock.Images;

namespace Documentation.Examples;

internal static class ImagesExamples
{
    internal static async Task BuildAsync(DockerEngine docker, string solutionDirectory, string feedToken)
    {
        // snippet: Images.Build
        var image = await docker.BuildImageAsync(new ImageBuildOptions
        {
            Tag = "orders-api:test",
            ContextPath = solutionDirectory,
            Dockerfile = "src/Orders.Api/Dockerfile",
            Arguments = { ["CONFIGURATION"] = "Release" },
            Secrets = { ["feed-token"] = feedToken },
        });

        await using var api = await docker.CreateContainerAsync(new ContainerOptions
        {
            Image = image.Id,
            Ports = [new PortBinding(8080)],
        });
        // endsnippet
    }
}
