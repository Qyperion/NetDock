using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Containers;

public sealed class ContainerStateTests
{
    [Fact]
    public async Task GetStateAsync_NeverStarted_HasNoTimesAndNoExitCode()
    {
        // Act
        var state = await GetStateAsync("""{"Status":"created","StartedAt":"0001-01-01T00:00:00Z","FinishedAt":"0001-01-01T00:00:00Z","ExitCode":0}""");

        // Assert
        Assert.Equal(new ContainerState { Status = ContainerStatus.Created }, state);
    }

    [Fact]
    public async Task GetStateAsync_RunningAgain_HasNoExitCode()
    {
        // Act
        var state = await GetStateAsync(
            """{"Status":"running","StartedAt":"2026-05-01T10:00:02.123456789Z","FinishedAt":"2026-05-01T10:00:01Z","ExitCode":0,"Health":{"Status":"starting","Log":[]}}""");

        // Assert
        var expected = new ContainerState
        {
            Status = ContainerStatus.Running,
            StartedAt = new DateTimeOffset(2026, 5, 1, 10, 0, 2, TimeSpan.Zero).AddTicks(1234567),
            FinishedAt = new DateTimeOffset(2026, 5, 1, 10, 0, 1, TimeSpan.Zero),
            Health = ContainerHealth.Starting,
        };
        Assert.Equal(expected, state);
    }

    [Theory]
    [InlineData("exited", ContainerStatus.Exited)]
    [InlineData("dead", ContainerStatus.Dead)]
    public async Task GetStateAsync_Stopped_HasExitCode(string status, ContainerStatus expected)
    {
        // Act
        var state = await GetStateAsync($$"""{"Status":"{{status}}","StartedAt":"2026-05-01T10:00:00Z","FinishedAt":"2026-05-01T10:00:01Z","ExitCode":137}""");

        // Assert
        Assert.Equal(expected, state.Status);
        Assert.Equal(137, state.ExitCode);
    }

    private static async Task<ContainerState> GetStateAsync(string state)
    {
        await using var engine = new FakeEngineHandler()
            .Answer(HttpMethod.Get, "containers/c1/json", HttpStatusCode.OK, FakeEngineHandler.Inspection(state))
            .CreateEngine();
        return await new DockerContainer(engine, "c1", "db").GetStateAsync();
    }
}
