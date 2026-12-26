using NetDock.Engine;

using System.Net;

namespace NetDock.Tests.Fakes;

public sealed class FakeEngineHandlerTests
{
    private static readonly EngineRequest Create = new(HttpMethod.Post, "containers/create?name=db", "create container 'db'")
    {
        Content = new StringContent("""{"Image":"alpine"}"""),
    };

    [Fact]
    public async Task Requests_AfterAnAnswer_HoldMethodPathQueryAndBody()
    {
        // Arrange
        var handler = new FakeEngineHandler().Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created, "{}");
        using var client = handler.CreateClient();

        // Act
        var status = await client.SendAsync(Create, CancellationToken.None);

        // Assert
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("POST containers/create?name=db", request.ToString());
        Assert.Equal("containers/create", request.Path);
        Assert.Equal("?name=db", request.Query);
        Assert.Equal("""{"Image":"alpine"}""", request.Body);
    }

    [Fact]
    public async Task Answer_SeveralForOnePath_AreGivenInTurnAndTheLastOneRepeats()
    {
        // Arrange
        var handler = new FakeEngineHandler()
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.OK)
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Created);
        using var client = handler.CreateClient();

        // Act
        HttpStatusCode[] statuses =
        [
            await client.SendAsync(Create, CancellationToken.None),
            await client.SendAsync(Create, CancellationToken.None),
            await client.SendAsync(Create, CancellationToken.None),
        ];

        // Assert
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.Created], statuses);
    }

    [Fact]
    public async Task Requests_WithoutAnAnswer_FailAndNameTheRequest()
    {
        // Arrange
        var handler = new FakeEngineHandler().Answer(HttpMethod.Get, "containers/create", HttpStatusCode.OK);
        using var client = handler.CreateClient();

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(Create, CancellationToken.None));

        // Assert
        Assert.Equal("The test has no answer for POST containers/create?name=db.", exception.Message);
    }
}
