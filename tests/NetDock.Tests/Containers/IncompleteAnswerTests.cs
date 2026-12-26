using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Containers;

/// <summary>An answer without a field that every engine sends. Without a check its place would be empty, and that would show only
/// later and somewhere else.</summary>
public sealed class IncompleteAnswerTests
{
    private readonly FakeEngineHandler _handler = new();
    private readonly DockerContainer _container;

    public IncompleteAnswerTests() => _container = new DockerContainer(_handler.CreateEngine(), "c1", "db");

    [Theory]
    [InlineData("""{"Status":"running"}""", """{"80/tcp":[{"HostPort":"32768"}]}""", "HostIp")]
    [InlineData("""{"Status":"running"}""", """{"80/tcp":[{"HostIp":"0.0.0.0"}]}""", "HostPort")]
    [InlineData("{}", "{}", "Status")]
    [InlineData("""{"Status":"running","Health":{}}""", "{}", "Status")]
    [InlineData("""{"Status":"running","Health":{"Status":"healthy","Log":[{"ExitCode":0,"Output":""}]}}""", "{}", "Start")]
    [InlineData("""{"Status":"running","Health":{"Status":"healthy","Log":[{"Start":"2026-05-01T10:00:00Z","Output":""}]}}""", "{}", "ExitCode")]
    [InlineData("""{"Status":"running","Health":{"Status":"healthy","Log":[{"Start":"2026-05-01T10:00:00Z","ExitCode":0}]}}""", "{}", "Output")]
    public async Task GetStateAsync_InspectionWithoutAField_ThrowsAndNamesIt(string state, string openPorts, string field)
    {
        // Arrange
        _handler.Answer(HttpMethod.Get, "containers/c1/json", HttpStatusCode.OK, FakeEngineHandler.Inspection(state, openPorts));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _container.GetStateAsync());

        // Assert
        Assert.StartsWith("Docker failed to inspect container 'db': unexpected answer. ", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"'{field}'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}", "StatusCode")]
    [InlineData("""{"StatusCode":0,"Error":{}}""", "Message")]
    public async Task WaitForExitAsync_AnswerWithoutAField_ThrowsAndNamesIt(string answer, string field)
    {
        // Arrange
        _handler
            .Answer(
                HttpMethod.Get,
                "containers/c1/json",
                HttpStatusCode.OK,
                FakeEngineHandler.Inspection("""{"Status":"running","StartedAt":"2026-05-01T10:00:00Z"}"""))
            .Answer(HttpMethod.Post, "containers/c1/wait", HttpStatusCode.OK, answer);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _container.WaitForExitAsync());

        // Assert
        Assert.StartsWith("Docker failed to watch container 'db': unexpected answer. ", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"'{field}'", exception.Message, StringComparison.Ordinal);
    }
}
