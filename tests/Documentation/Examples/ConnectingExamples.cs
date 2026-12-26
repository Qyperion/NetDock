using NetDock;

namespace Documentation.Examples;

internal static class ConnectingExamples
{
    internal static async Task OptionsAsync()
    {
        // snippet: Connecting.Options
        await using var docker = await DockerEngine.ConnectAsync(new DockerEngineOptions
        {
            Endpoint = new Uri("tcp://build-server:2375"),
            ReadinessTimeout = TimeSpan.FromMinutes(3),
            Log = Console.WriteLine,
        });
        // endsnippet
    }

    internal static async Task TlsAsync()
    {
        // snippet: Connecting.Tls
        await using var docker = await DockerEngine.ConnectAsync(new DockerEngineOptions
        {
            Endpoint = new Uri("tcp://build-server:2376"),
            CertificateDirectory = "/home/ci/certificates",
        });
        // endsnippet
    }
}
