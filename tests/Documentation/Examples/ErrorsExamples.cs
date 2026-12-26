using NetDock;
using NetDock.Containers;

using System.Net;

namespace Documentation.Examples;

internal static class ErrorsExamples
{
    internal static async Task CatchAsync(DockerContainer api)
    {
        // snippet: Errors.Catch
        try
        {
            await api.StartAsync();
            await api.WaitForHttpAsync(8080, "/health");
        }
        catch (ContainerNotReadyException exception) when (exception.ExitCode is not null)
        {
            Console.WriteLine($"The API ended with exit code {exception.ExitCode}.");
        }
        catch (DockerException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            Console.WriteLine("The container or its network does not exist.");
        }
        // endsnippet
    }

    internal static async Task CleanupFailedAsync()
    {
        // snippet: Errors.CleanupFailed
        await using var docker = await DockerEngine.ConnectAsync(new DockerEngineOptions
        {
            CleanupFailed = exception => Console.WriteLine($"Something may be left: {exception.Message}"),
        });
        // endsnippet
    }
}
