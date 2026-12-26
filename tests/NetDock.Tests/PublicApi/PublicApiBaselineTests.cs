using NetDock.Tests.Fakes;

namespace NetDock.Tests.PublicApi;

public sealed class PublicApiBaselineTests
{
    private const string AcceptVariable = "ACCEPT_PUBLIC_API";

    [Fact]
    public void Render_PublicApi_MatchesTheBaseline()
    {
        // Arrange
        var assembly = typeof(DockerEngine).Assembly;

        // Act
        var actual = PublicApiSnapshot.Render(assembly);

        // Assert
        var baselinePath = Path.Combine(Repository.Root, "tests", "NetDock.Tests", "PublicApi", "NetDock.txt");
        if (Environment.GetEnvironmentVariable(AcceptVariable) == "1")
            File.WriteAllText(baselinePath, actual);

        var expected = File.Exists(baselinePath) ? File.ReadAllText(baselinePath).ReplaceLineEndings("\n") : "";
        if (expected == actual)
            return;

        var received = Path.Combine(Repository.Root, "artifacts", "public-api", "NetDock.received.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(received)!);
        File.WriteAllText(received, actual);
        var expectedLines = PublicApiSnapshot.Qualify(expected);
        var actualLines = PublicApiSnapshot.Qualify(actual);
        var removed = expectedLines.Except(actualLines).ToArray();
        var added = actualLines.Except(expectedLines).ToArray();
        Assert.Fail(
            $"The public API differs from {Path.GetRelativePath(Repository.Root, baselinePath)}: {removed.Length} removed, {added.Length} added. "
            + $"Review the change, then rerun with {AcceptVariable}=1 to accept it. Received: {Path.GetRelativePath(Repository.Root, received)}\n"
            + string.Join("\n", removed.Take(25).Select(l => "- " + l).Concat(added.Take(25).Select(l => "+ " + l))));
    }
}
