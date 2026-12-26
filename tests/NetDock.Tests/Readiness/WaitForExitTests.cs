using NetDock.Tests.Fakes;

namespace NetDock.Tests.Readiness;

public sealed class WaitForExitTests
{
    private readonly FakeContainer _fake = new();

    [Fact]
    public async Task WaitForExitAsync_ContainerStops_ReturnsItsExitCode()
    {
        // Act
        var waiting = _fake.Container.WaitForExitAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        var early = waiting.IsCompleted;
        _fake.Exit(3);
        var exitCode = await waiting.WaitAsync(Eventually.Limit);

        // Assert
        Assert.False(early);
        Assert.Equal(3, exitCode);
        Assert.Equal("?condition=not-running", Assert.Single(_fake.Engine.Requests, r => r.Path == "containers/c1/wait").Query);
    }

    [Theory]
    [InlineData("""{"StatusCode":-1,"Error":{"Message":"the engine shuts down"}}""", "the engine shuts down")]
    [InlineData("", "unexpected answer.")]
    public async Task WaitForExitAsync_AnswerWithoutAnExitCode_Throws(string answer, string reason)
    {
        // Arrange
        _fake.EndWatch(answer);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _fake.Container.WaitForExitAsync().WaitAsync(Eventually.Limit));

        // Assert
        Assert.StartsWith($"Docker failed to watch container 'db': {reason}", exception.Message, StringComparison.Ordinal);
    }
}
