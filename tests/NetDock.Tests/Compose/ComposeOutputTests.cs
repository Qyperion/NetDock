using NetDock.Compose;

namespace NetDock.Tests.Compose;

public sealed class ComposeOutputTests
{
    private readonly ComposeOutput _output = new();

    // The words of Compose 2.22, which has two spaces before the status, and of Compose 5.8, which has one after it.
    [Fact]
    public void PendingNetworks_NetworksWithEveryStatus_AreThoseThatAreStillBeingCreated()
    {
        // Act
        Add(
            " Network orders_default  Creating",
            " Network orders_front Creating ",
            " Volume \"orders_data\"  Creating",
            " Network orders_back  Creating",
            " Network orders_full Creating ",
            " Network orders_closed  Creating",
            " Container orders-web-1 Creating ",
            " Network orders_back  Created",
            " Network orders_full failed to create network orders_full: Error response from daemon: no address pool ",
            " Network orders_closed  Error",
            "#5 0.1 Network of_a_build Creating");

        // Assert
        Assert.Equal(["orders_default", "orders_front"], _output.PendingNetworks.Order());
    }

    [Fact]
    public void PendingContainers_ContainersWithEveryStatus_AreThoseThatHaveNotCome()
    {
        // Act
        Add(
            " Network orders_default  Creating",
            " Container orders-web-1  Creating",
            " Container orders-api-1 Creating ",
            " Container orders-db-1  Creating",
            " Container orders-db-1  Created",
            " Container orders-job-1 Creating ",
            " Container orders-job-1 Error response from daemon: invalid mount config ",
            "#5 0.1 Container of-a-build Creating");

        // Assert
        Assert.Equal(["orders-api-1", "orders-web-1"], _output.PendingContainers.Order());
    }

    [Fact]
    public void Warnings_LinesOfAllKinds_AreOnlyThoseOfComposeItself()
    {
        // Arrange
        const string warning = """time="2026-05-01T10:00:00Z" level=warning msg="The \"TAG\" variable is not set. Defaulting to a blank string." """;

        // Act
        Add(
            warning,
            """time="2026-05-01T10:00:00Z" level=info msg="Nothing of interest" """,
            """#5 0.1 time="2026-05-01T10:00:00Z" level=warning msg="from a build" """,
            """time="2026-05-01T10:00:00Z" level=warning msg="COMPOSE_BAKE=false is deprecated, support for internal compose builder will be removed in next release" """,
            "",
            " Container orders-web-1  Started");

        // Assert
        Assert.Equal([warning], _output.Warnings);
    }

    private void Add(params string[] lines) => Array.ForEach(lines, _output.Add);
}
