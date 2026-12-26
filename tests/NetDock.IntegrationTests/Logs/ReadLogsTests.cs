using NetDock.IntegrationTests.Infrastructure;
using NetDock.Logs;

namespace NetDock.IntegrationTests.Logs;

public sealed class ReadLogsTests(EngineFixture docker)
{
    [Fact]
    public async Task ReadLogsAsync_FinishedContainer_ReturnsBothOutputsAsTheDockerCommandDoes()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "echo перший; echo; echo помилка >&2; printf 'no line break'");
        await DockerCommand.RunAsync("wait", container.Id);

        // Act
        var lines = await container.ReadLogsAsync().ToListAsync();

        // Assert
        Assert.Equal(["перший", "", "no line break"], lines.Where(l => l.Source == LogSource.Output).Select(l => l.Text));
        Assert.Equal(["помилка"], lines.Where(l => l.Source == LogSource.Error).Select(l => l.Text));
        Assert.Equal(await DockerCommand.RunAsync("logs", container.Id), string.Join('\n', lines.Where(l => l.Source == LogSource.Output).Select(l => l.Text)));
    }

    [Fact]
    public async Task ReadLogsAsync_LineThatTheEngineCutsIntoParts_IsWhole()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "alpine", "awk", "BEGIN { for (i = 0; i < 10000; i++) printf \"%d€\", i; print \"\" }");
        await DockerCommand.RunAsync("wait", container.Id);

        // Act
        var lines = await container.ReadLogsAsync().ToListAsync();

        // Assert
        // Docker Engine 23 itself loses a character that it cuts in two, so the command tells what the line is.
        Assert.Equal(await DockerCommand.RunAsync("logs", container.Id), Assert.Single(lines).Text);
    }

    [Fact]
    public async Task ReadLogsAsync_ContainerWithATerminal_ReturnsItsLines()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(docker.Engine, "--tty", "alpine", "sh", "-c", "echo first; echo second >&2");
        await DockerCommand.RunAsync("wait", container.Id);

        // Act
        var lines = await container.ReadLogsAsync().ToListAsync();

        // Assert
        Assert.Equal([new LogLine(LogSource.Output, "first"), new LogLine(LogSource.Output, "second")], lines);
    }

    [Fact]
    public async Task ReadLogsAsync_SinceTheLastStartOrTail_LeavesOutTheRest()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "[ -f /ran ] && echo second run || echo first run; touch /ran; echo end");
        await DockerCommand.RunAsync("wait", container.Id);
        await container.StartAsync();
        await DockerCommand.RunAsync("wait", container.Id);
        var state = await container.GetStateAsync();
        var start = state.StartedAt - TimeSpan.FromMilliseconds(50);

        // Act
        var all = await container.ReadLogsAsync().ToListAsync();
        var sinceStart = await container.ReadLogsAsync(new LogOptions { Since = start }).ToListAsync();
        var tail = await container.ReadLogsAsync(new LogOptions { Tail = 3 }).ToListAsync();

        // Assert
        Assert.Equal(["first run", "end", "second run", "end"], all.Select(l => l.Text));
        Assert.Equal(["second run", "end"], sinceStart.Select(l => l.Text));
        Assert.Equal(["end", "second run", "end"], tail.Select(l => l.Text));
    }

    [Fact]
    public async Task ReadLogsAsync_Follow_ReturnsLinesAsTheyComeAndEndsWithTheContainer()
    {
        // Arrange
        await using var container = await DockerCommand.StartContainerAsync(
            docker.Engine, "alpine", "sh", "-c", "while [ ! -f /last ]; do echo tick; sleep 0.1; done; echo last");
        var lines = new List<string>();

        // Act
        await foreach (var line in container.ReadLogsAsync(new LogOptions { Follow = true }))
        {
            lines.Add(line.Text);
            if (lines.Count == 3)
                await DockerCommand.RunAsync("exec", container.Id, "touch", "/last");
        }

        // Assert
        Assert.True(lines.Count > 3);
        Assert.Equal("last", lines[^1]);
        Assert.All(lines[..^1], l => Assert.Equal("tick", l));
    }
}
