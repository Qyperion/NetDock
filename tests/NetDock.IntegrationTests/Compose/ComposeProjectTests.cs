using NetDock.Compose;
using NetDock.IntegrationTests.Infrastructure;

using System.Collections.Concurrent;

namespace NetDock.IntegrationTests.Compose;

public sealed class ComposeProjectTests(EngineFixture docker)
{
    [Fact]
    public async Task StartComposeProjectAsync_ServicesOfTwoFiles_WorkTogetherAndHaveTheMethodsOfAContainer()
    {
        // Arrange
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services:
                  web:
                    build: { context: ./web, {{ComposeFile.Labels}} }
                    depends_on: { cache: { condition: service_healthy } }
                    environment: { GREETING: "${GREETING}" }
                    {{ComposeFile.Labels}}
                  cache:
                    image: redis:alpine
                    healthcheck: { test: redis-cli ping, interval: 200ms }
                    {{ComposeFile.Labels}}
                {{ComposeFile.DefaultNetwork}}
                """,
            // Its paths start at the directory of the first file.
            ["overrides/test.yaml"] = """
                services:
                  web: { ports: ["80"], volumes: ["./web/page.txt:/page.txt:ro"] }
                """,
            ["web/Dockerfile"] = """
                FROM redis:alpine
                COPY serve.sh /
                CMD ["sh", "/serve.sh"]
                """,
            // Reads the request first: closing a connection with something unread in it can take the answer away.
            ["web/serve.sh"] = """
                echo Serving
                exec nc -lk -p 80 -e sh -c '
                    while read -r header && [ ${#header} -gt 1 ]; do :; done
                    printf "HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n"
                    cat /page.txt
                    redis-cli -h cache ping'
                """,
            ["web/page.txt"] = "the page\n",
        };
        const string greeting = "it's \"quoted\" $HOME два";
        using var http = new HttpClient();

        // Act
        await using var project = await docker.Engine.StartComposeProjectAsync(new ComposeOptions
        {
            Files = [Path.Combine(files.DirectoryPath, "compose.yaml"), Path.Combine(files.DirectoryPath, "overrides", "test.yaml")],
            Environment = { ["GREETING"] = greeting },
        });
        var web = await project.GetContainerAsync("web");
        await web.WaitForLogAsync("Serving");
        await web.WaitForHttpAsync(80);

        // Assert
        Assert.Equal("the page\nPONG\n", await http.GetStringAsync($"http://{await web.GetHostEndpointAsync(80)}/"));
        Assert.Equal(greeting, await DockerCommand.RunAsync("exec", web.Id, "printenv", "GREETING"));
        await web.DisposeAsync();
        Assert.Equal("running web", await DockerCommand.RunAsync(
            "inspect", "--format", """{{.State.Status}} {{index .Config.Labels "com.docker.compose.service"}}""", web.Id));

        await project.DisposeAsync();
        Assert.Empty(await ForeignProject.FindPartsAsync(project.Name));
    }

    // With the usual name of the project the test would take over the containers of the developer, and remove them with their data.
    [Fact]
    public async Task DisposeAsync_DeveloperUsesTheSameFiles_RemovesOnlyItsOwnProject()
    {
        // Arrange
        var engine = docker.Engine;
        await using var network = new NetworkName();
        await network.CreateAsync();
        var image = TestRun.UniqueName("image");
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services:
                  built:
                    build: { context: ., {{ComposeFile.Labels}} }
                    volumes: ["data:/data", "/anonymous"]
                    networks: [own, foreign]
                  named:
                    build: { context: ., {{ComposeFile.Labels}} }
                    image: {{image}}
                    networks: [own]
                networks: { own: { {{ComposeFile.Labels}} }, foreign: { name: {{network.Value}}, external: true } }
                volumes: { data: { {{ComposeFile.Labels}} } }
                """,
            ["Dockerfile"] = "FROM alpine\nCMD [\"sleep\", \"600\"]\n",
        };
        var file = Path.Combine(files.DirectoryPath, "compose.yaml");
        await using var ofTheDeveloper = new ForeignProject(file);
        await ofTheDeveloper.StartAsync();
        await using var project = await engine.StartComposeProjectAsync(new ComposeOptions { Files = [file] });
        var anonymousVolume = await DockerCommand.RunAsync(
            "inspect", "--format", """{{range .Mounts}}{{if eq .Destination "/anonymous"}}{{.Name}}{{end}}{{end}}""", $"{project.Name}-built-1");
        Assert.Equal(PartsOf(project.Name), await ForeignProject.FindPartsAsync(project.Name));
        Assert.Equal(anonymousVolume, await TestContainer.FindVolumesAsync(anonymousVolume));

        // Act
        await project.DisposeAsync();

        // Assert
        Assert.Empty(await ForeignProject.FindPartsAsync(project.Name));
        Assert.Empty(await TestContainer.FindVolumesAsync(anonymousVolume));
        Assert.NotEmpty(await network.FindAsync());
        Assert.Equal(PartsOf(ofTheDeveloper.Name).Prepend(image), await ForeignProject.FindPartsAsync(ofTheDeveloper.Name));
        Assert.Equal("running\nrunning", await DockerCommand.RunAsync(
            "inspect", "--format", "{{.State.Status}}", $"{ofTheDeveloper.Name}-built-1", $"{ofTheDeveloper.Name}-named-1"));

        static string[] PartsOf(string project) =>
            [$"{project}-built", $"{project}-built-1", $"{project}-named-1", $"{project}_data", $"{project}_own"];
    }

    // Compose only warns about it, and the test works with the data of somebody else.
    [Fact]
    public async Task DisposeAsync_VolumeOfAnotherProject_StaysAndTheLogHasTheWarning()
    {
        // Arrange
        _ = docker.Engine;
        var log = new ConcurrentQueue<string>();
        await using var engine = await DockerEngine.ConnectAsync(new DockerEngineOptions { Log = log.Enqueue });
        var volume = TestRun.UniqueName("volume");
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services: { db: { image: alpine, volumes: ["data:/data"], {{ComposeFile.Sleep}} } }
                volumes: { data: { name: {{volume}}, {{ComposeFile.Labels}} } }
                {{ComposeFile.DefaultNetwork}}
                """,
        };
        var file = Path.Combine(files.DirectoryPath, "compose.yaml");
        await using var other = new ForeignProject(file);
        await other.StartAsync();
        var project = await engine.StartComposeProjectAsync(new ComposeOptions { Files = [file] });

        // Act
        await project.DisposeAsync();

        // Assert
        Assert.Contains(volume, await ForeignProject.FindPartsAsync(other.Name));
        Assert.Contains(log, l => l.Contains("level=warning") && l.Contains(volume) && l.Contains(other.Name));
    }
}
