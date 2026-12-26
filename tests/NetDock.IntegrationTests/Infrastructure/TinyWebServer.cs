using NetDock.Containers;

namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>A container that writes <c>Ready</c> to its log and then answers on port 80. Only a request for its own id
/// succeeds, so a port that leads to another container does not pass for the right one.</summary>
internal static class TinyWebServer
{
    // Later runs print Ready only after a pause, so a wait that accepts the line of an earlier run returns too early and fails the
    // test.
    private const string Script =
        """
        [ -f /ran ] && sleep 0.1
        touch /ran
        echo Ready
        exec nc -lk -p 80 -e sh -c '
            read -r method path version
            while read -r header && [ ${#header} -gt 1 ]; do :; done
            [ "$path" = "/$HOSTNAME" ] && status="200 OK" || status="404 Not Found"
            printf "HTTP/1.1 $status\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"'
        """;

    /// <summary>Options with the label of this run, and a host port that Docker chooses.</summary>
    public static ContainerOptions Options => TestContainer.Options("sh", "-c", Script) with { Ports = [new PortBinding(80)] };

    /// <summary>The only path that this container answers with success.</summary>
    public static string PathOf(DockerContainer container) => $"/{container.Id[..12]}";
}
