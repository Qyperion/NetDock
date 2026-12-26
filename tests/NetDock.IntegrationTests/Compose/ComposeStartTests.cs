using NetDock.Compose;
using NetDock.Containers;
using NetDock.IntegrationTests.Infrastructure;

using System.Net;

namespace NetDock.IntegrationTests.Compose;

public sealed class ComposeStartTests(EngineFixture docker)
{
    private readonly string _name = TestRun.UniqueName("project");

    [Fact]
    public async Task StartComposeProjectAsync_NameOfAnotherProject_ThrowsUnlessItIsToBeReplaced()
    {
        // Arrange: "docker compose down" has left the data.
        var engine = docker.Engine;
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services: { db: { image: alpine, volumes: ["data:/data"], {{ComposeFile.Sleep}} } }
                volumes: { data: { {{ComposeFile.Labels}} } }
                {{ComposeFile.DefaultNetwork}}
                """,
        };
        await using var other = new ForeignProject(PathOf(files));
        await other.StartAsync();
        await DockerCommand.RunAsync("exec", $"{other.Name}-db-1", "touch", "/data/precious");
        await other.DownAsync();
        var options = new ComposeOptions { Files = [PathOf(files)], ProjectName = other.Name };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => engine.StartComposeProjectAsync(options));

        // Assert
        Assert.Contains($" It has volume '{other.Name}_data'. ", exception.Message, StringComparison.Ordinal);
        Assert.Equal($"{other.Name}_data", Assert.Single(await ForeignProject.FindPartsAsync(other.Name)));

        // Act
        await using var project = await engine.StartComposeProjectAsync(options with { ReplaceExisting = true });

        // Assert
        Assert.Empty(await DockerCommand.RunAsync("exec", $"{other.Name}-db-1", "ls", "/data"));
    }

    // For example two test projects of one solution. Neither may take the containers of the other for its own.
    [Fact]
    public async Task StartComposeProjectAsync_SeveralStartsWithOneNameAtTheSameTime_OnlyOneSucceedsAndKeepsItsProject()
    {
        // Arrange
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services: { web: { image: alpine, {{ComposeFile.Sleep}} } }
                {{ComposeFile.DefaultNetwork}}
                """,
        };
        var options = new ComposeOptions { Files = [PathOf(files)], ProjectName = _name };

        // Act
        var starts = Enumerable.Range(0, 4).Select(_ => docker.Engine.StartComposeProjectAsync(options)).ToArray();
        await Record.ExceptionAsync(() => Task.WhenAll(starts));

        // Assert
        await using var project = await Assert.Single(starts, s => s.IsCompletedSuccessfully);
        Assert.All(
            starts.Where(s => s.IsFaulted),
            s => Assert.Equal(HttpStatusCode.Conflict, Assert.IsType<DockerException>(s.Exception!.InnerException).StatusCode));
        Assert.Equal([$"{_name}-web-1", $"{_name}_default", $"{_name}_netdock"], await ForeignProject.FindPartsAsync(_name));

        // Act
        await project.RemoveAsync();

        // Assert
        Assert.Empty(await ForeignProject.FindPartsAsync(_name));
    }

    // For example a run that was stopped in the debugger ends after the next one has begun.
    [Fact]
    public async Task DisposeAsync_AnotherStartHasReplacedTheProject_LeavesThatAlone()
    {
        // Arrange
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services: { web: { image: alpine, volumes: ["data:/data"], {{ComposeFile.Sleep}} } }
                volumes: { data: { {{ComposeFile.Labels}} } }
                {{ComposeFile.DefaultNetwork}}
                """,
        };
        var options = new ComposeOptions { Files = [PathOf(files)], ProjectName = _name, ReplaceExisting = true };
        var replaced = await docker.Engine.StartComposeProjectAsync(options);
        await using var project = await docker.Engine.StartComposeProjectAsync(options);

        // Act
        await replaced.DisposeAsync();

        // Assert
        Assert.Equal([$"{_name}-web-1", $"{_name}_data", $"{_name}_default", $"{_name}_netdock"], await ForeignProject.FindPartsAsync(_name));

        // Act
        await project.DisposeAsync();

        // Assert
        Assert.Empty(await ForeignProject.FindPartsAsync(_name));
    }

    [Fact]
    public async Task StartComposeProjectAsync_ReplacedWhileItWaitsForAService_ThrowsAndLeavesTheOtherAlone()
    {
        // Arrange: the second service of the first project waits in vain for the first one.
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services:
                  db: { image: alpine, healthcheck: { test: "true", interval: 1h }, {{ComposeFile.Sleep}} }
                  api: { image: alpine, depends_on: { db: { condition: service_healthy } }, {{ComposeFile.Sleep}} }
                {{ComposeFile.DefaultNetwork}}
                """,
        };
        var options = new ComposeOptions { Files = [PathOf(files)], ProjectName = _name, ReplaceExisting = true };
        var replaced = docker.Engine.StartComposeProjectAsync(options);
        await Eventually.IsTrueAsync(
            "the first service runs",
            async () => await DockerCommand.RunAsync("ps", "--quiet", "--filter", $"label=com.docker.compose.project={_name}") != "");

        // Act
        await using var project = await docker.Engine.StartComposeProjectAsync(options with { Services = ["db"] });
        var exception = await Assert.ThrowsAsync<DockerException>(() => replaced);

        // Assert
        Assert.Equal($"Docker failed to start Compose project '{_name}': another start has replaced it meanwhile.", exception.Message);
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal(ContainerStatus.Running, (await (await project.GetContainerAsync("db")).GetStateAsync()).Status);
    }

    // Compose ends at the first error, and the engine still creates the other containers.
    [Fact]
    public async Task StartComposeProjectAsync_OneOfManyContainersCannotBeCreated_LeavesNothing()
    {
        // Arrange
        var others = Enumerable.Range(1, 8).Select(i => $$"""  s{{i}}: { image: alpine, volumes: ["data:/data", "/anonymous"], {{ComposeFile.Sleep}} }""");
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services:
                {{string.Join('\n', others)}}
                  broken:
                    image: alpine
                    volumes: [{ type: bind, source: "/missing/${SECRET}", target: /data, bind: { create_host_path: false } }]
                    {{ComposeFile.Labels}}
                volumes: { data: { {{ComposeFile.Labels}} } }
                {{ComposeFile.DefaultNetwork}}
                """,
        };
        var options = new ComposeOptions { Files = [PathOf(files)], ProjectName = _name, SecretEnvironment = { ["SECRET"] = "t0ken" } };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.StartComposeProjectAsync(options));
        // By then all containers would be there that the library had not waited for.
        await Task.Delay(TimeSpan.FromSeconds(1));

        // Assert
        Assert.StartsWith($"Docker failed to start Compose project '{_name}': exit code 1.\n", exception.Message, StringComparison.Ordinal);
        Assert.Contains("/missing/***", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("t0ken", exception.Message, StringComparison.Ordinal);
        Assert.Empty(await ForeignProject.FindPartsAsync(_name));
        // One that comes back with a container has no label.
        Assert.Empty(await TestContainer.FindVolumesAsync($"{_name}_data"));
    }

    // Compose only tells that the container has failed, and the reason would be gone with its log.
    [Fact]
    public async Task StartComposeProjectAsync_ServiceThatAnotherNeedsFails_ThrowsWithItsLogAndLeavesNothing()
    {
        // Arrange
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services:
                  migration: { image: alpine, command: [sh, -c, "echo no user ${SECRET}; exit 3"], {{ComposeFile.Labels}} }
                  api: { image: alpine, depends_on: { migration: { condition: service_completed_successfully } }, {{ComposeFile.Sleep}} }
                {{ComposeFile.DefaultNetwork}}
                """,
        };
        var options = new ComposeOptions { Files = [PathOf(files)], ProjectName = _name, SecretEnvironment = { ["SECRET"] = "t0ken" } };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => docker.Engine.StartComposeProjectAsync(options));

        // Assert
        Assert.EndsWith(
            $"\nContainer '{_name}-migration-1':\nState: Exited, exit code 3\nEnd of its log:\nno user ***", exception.Message, StringComparison.Ordinal);
        Assert.Empty(await ForeignProject.FindPartsAsync(_name));
    }

    // The restart policy hides the failure from Compose, which only tells of the service that needs the failed one.
    [Fact]
    public async Task StartComposeProjectAsync_ServiceFailsAgainAndAgain_ThrowsWithItsLog()
    {
        // Arrange: the second service becomes unhealthy when the first one has failed and runs again.
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services:
                  db:
                    image: alpine
                    restart: always
                    volumes: ["shared:/shared"]
                    command: [sh, -c, "echo the password is missing; echo >> /shared/starts; exit 1"]
                    {{ComposeFile.Labels}}
                  api:
                    image: alpine
                    volumes: ["shared:/shared"]
                    healthcheck: { test: "until [ $$(wc -l < /shared/starts) -ge 2 ]; do sleep 0.1; done; false", timeout: 60s, interval: 1s, retries: 1 }
                    command: sleep 600
                    init: true
                    {{ComposeFile.Labels}}
                  web: { image: alpine, depends_on: { api: { condition: service_healthy } }, {{ComposeFile.Sleep}} }
                volumes: { shared: { {{ComposeFile.Labels}} } }
                {{ComposeFile.DefaultNetwork}}
                """,
        };

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => docker.Engine.StartComposeProjectAsync(new ComposeOptions { Files = [PathOf(files)], ProjectName = _name }));

        // Assert
        Assert.Contains($"\nContainer '{_name}-db-1':\nState: ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("\nthe password is missing", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartComposeProjectAsync_Cancelled_LeavesNothing()
    {
        // Arrange: the second service waits in vain for the first one.
        using var files = new BuildContext
        {
            ["compose.yaml"] = $$"""
                services:
                  db: { image: alpine, healthcheck: { test: "true", interval: 1h }, {{ComposeFile.Sleep}} }
                  api: { image: alpine, depends_on: { db: { condition: service_healthy } }, {{ComposeFile.Sleep}} }
                {{ComposeFile.DefaultNetwork}}
                """,
        };
        using var cancellation = new CancellationTokenSource();
        var start = docker.Engine.StartComposeProjectAsync(new ComposeOptions { Files = [PathOf(files)], ProjectName = _name }, cancellation.Token);
        await Eventually.IsTrueAsync(
            "the first service runs",
            async () => await DockerCommand.RunAsync("ps", "--quiet", "--filter", $"label=com.docker.compose.project={_name}") != "");

        // Act
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);

        // Assert
        Assert.Empty(await ForeignProject.FindPartsAsync(_name));
    }

    private static string PathOf(BuildContext files) => Path.Combine(files.DirectoryPath, "compose.yaml");
}
