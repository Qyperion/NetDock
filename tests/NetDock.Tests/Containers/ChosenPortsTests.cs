using NetDock.Containers;
using NetDock.Tests.Fakes;

namespace NetDock.Tests.Containers;

/// <summary>What the library believes when Docker Desktop names a host port that Docker has chosen.</summary>
public sealed class ChosenPortsTests
{
    private const string Loopback = "127.0.0.1";
    private const string Everywhere = "0.0.0.0";

    private static readonly ContainerInspection.PublishedPort Chosen = new("");

    private readonly FakeClock _clock = new();
    private readonly ChosenPorts _ports;

    // The container as the engine tells it.
    private DateTimeOffset _engineTime = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
    private DateTimeOffset _startedAt;
    private DateTimeOffset _finishedAt;
    private ContainerInspection.PublishedPort[] _published = [Chosen];

    // When the engine answers, if it tells.
    private DateTimeOffset? _date;

    public ChosenPortsTests() => _ports = new ChosenPorts(_clock);

    [Fact]
    public void HideEarlierPorts_FirstRun_BelievesThePortAtOnce()
    {
        // Arrange
        Start();

        // Act & Assert
        Assert.Equal("1001", Look("1001"));
    }

    [Fact]
    public void HideEarlierPorts_PortOfTheRunBefore_DoesNotCountUntilItIsForgotten()
    {
        // Arrange
        Start();
        Look("1001");
        Restart();

        // Act
        var early = Look("1001");
        Pass(seconds: 29);
        var later = Look("1001");
        Pass(seconds: 2);
        var chosenAgain = Look("1001");

        // Assert
        Assert.Null(early);
        Assert.Null(later);
        Assert.Equal("1001", chosenAgain);
    }

    [Fact]
    public void HideEarlierPorts_PortOfTheRunBeforeStaysBesideTheNewOne_BelievesTheNewOne()
    {
        // Arrange
        Start();
        Look("1001");
        Restart();

        // Act
        var early = Look(Open(Everywhere, "1001"), Open(Everywhere, "1002"));
        Pass(seconds: 60);
        var later = Look(Open(Everywhere, "1001"), Open(Everywhere, "1002"));

        // Assert
        Assert.Equal("1002", early);
        Assert.Equal("1002", later);
    }

    // After many restarts almost every port has been one of this container.
    [Theory]
    [InlineData(1, null)]
    [InlineData(30, "1001")]
    public void HideEarlierPorts_PortOfTheRunBeforeTheLastOne_CountsWhenItIsForgotten(int secondsOfTheLastOne, string? expected)
    {
        // Arrange
        Start();
        Look("1001");
        Restart();
        Look("1002");
        Pass(secondsOfTheLastOne);
        Restart();

        // Act & Assert
        Assert.Equal(expected, Look("1001"));
    }

    [Fact]
    public void HideEarlierPorts_PortOfTheRunBeforeIsKnown_BelievesAnotherOneAtOnce()
    {
        // Arrange
        Start();
        List<string?> ports = [Look("1001")];

        // Act
        Restart();
        ports.Add(Look("1002"));
        Restart();
        ports.Add(Look("1003"));

        // Assert
        Assert.Equal(["1001", "1002", "1003"], ports);
    }

    // The port of the second run comes too late for it, and in the third run it looks new.
    [Fact]
    public void HideEarlierPorts_RunBeforeEndedBeforeItsPortWasNamed_BelievesNoPortUntilThatOneIsForgotten()
    {
        // Arrange
        Start();
        Look("1001");
        Restart();
        Look("1001");
        Restart();

        // Act
        var early = Look("1002");
        Pass(seconds: 10);
        var later = Look("1003");

        // Assert
        Assert.Null(early);
        Assert.Equal("1003", later);
    }

    [Fact]
    public void HideEarlierPorts_OnlyOnePortOfTheRunBeforeIsKnown_BelievesOnlyThatOneAtOnce()
    {
        // Arrange
        Start();
        LookAtBoth("1001", null);
        Restart();

        // Act
        var early = LookAtBoth("1003", "1002");
        Pass(seconds: 10);
        var later = LookAtBoth("1003", "1004");

        // Assert
        Assert.Equal(("1003", null), early);
        Assert.Equal(("1003", "1004"), later);
    }

    [Fact]
    public void HideEarlierPorts_SamePortForBothProtocols_KnowsThemApart()
    {
        // Arrange
        Start();
        LookAtBothProtocols("1001", "1002");
        Restart();

        // Act
        var early = LookAtBothProtocols("1003", "1002");
        var later = LookAtBothProtocols("1003", "1004");

        // Assert
        Assert.Equal(("1003", null), early);
        Assert.Equal(("1003", "1004"), later);
    }

    [Fact]
    public void HideEarlierPorts_ClockOfTheEngineIsSetBack_BelievesNoPortUntilTheOldOneIsForgotten()
    {
        // Arrange
        Start();
        Look("1001");
        Stop();
        Look();
        _engineTime -= TimeSpan.FromMinutes(1);
        Start();

        // Act
        var early = Look("1001");
        Pass(seconds: 10);
        var later = Look("1002");

        // Assert
        Assert.Null(early);
        Assert.Equal("1002", later);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void HideEarlierPorts_NobodyLookedAtTheRunBefore_BelievesNoPortUntilThatOneIsForgotten(
        bool isSecondStartByCaller, bool isThirdStartByCaller)
    {
        // Arrange
        Start();
        Look("1001");
        foreach (var isByCaller in new[] { isSecondStartByCaller, isThirdStartByCaller })
        {
            Stop();
            // Somebody else and the restart policy do not look at the container before they start it.
            if (isByCaller)
                Look();

            Start();
        }

        // Act
        var early = Look("1002");
        Pass(seconds: 10);
        var later = Look("1003");

        // Assert
        Assert.Null(early);
        Assert.Equal("1003", later);
    }

    [Fact]
    public void HideEarlierPorts_ContainerWasStoppedForAWhile_BelievesEveryPortAtOnce()
    {
        // Arrange
        Start();
        Stop();
        Pass(seconds: 10);
        Look();
        Start();

        // Act & Assert
        Assert.Equal("1001", Look("1001"));
    }

    [Fact]
    public void HideEarlierPorts_EndOfTheRunBeforeWasSeenAWhileAgo_BelievesEveryPortAtOnce()
    {
        // Arrange
        Start();
        Restart();
        Pass(seconds: 10);

        // Act & Assert
        Assert.Equal("1002", Look("1002"));
    }

    [Theory]
    [InlineData(9.9, null)]
    [InlineData(10, "1002")]
    public void HideEarlierPorts_EngineTellsHowLongAgoTheRunBeforeEnded_BelievesThePortWhenTheOldOneIsForgotten(
        double secondsSinceTheEnd, string? expected)
    {
        // Arrange
        Start();
        Stop();
        Start();
        _date = _finishedAt + TimeSpan.FromSeconds(secondsSinceTheEnd);

        // Act
        var port = Look("1002");

        // Assert
        Assert.Equal(expected, port);
    }

    [Fact]
    public void HideEarlierPorts_NobodyLookedBefore_BelievesThePortTenSecondsAfterTheFirstLook()
    {
        // Arrange
        Start();
        Stop();
        Start();
        Pass(seconds: 60);

        // Act
        var early = Look("1002");
        Pass(seconds: 10);
        var later = Look("1002");

        // Assert
        Assert.Null(early);
        Assert.Equal("1002", later);
    }

    [Fact]
    public void HideEarlierPorts_PortThatDoesNotCountYet_IsUncertainOnlyIfItIsOpen()
    {
        // Arrange
        Start();
        Stop();
        Start();

        // Act
        var named = LookAt(("80/tcp", "1001"), ("443/tcp", null));

        // Assert
        Assert.Equal(["80/tcp"], named.UncertainPorts);
    }

    [Fact]
    public void HideEarlierPorts_AnswerOfAnEarlierRunComesLate_ChangesNothing()
    {
        // Arrange
        Start();
        Look("1001");
        var late = Inspect(Open(Everywhere, "1001"));
        Restart();
        Look("1002");

        // Act
        var old = _ports.HideEarlierPorts(late, _engineTime).FindOpenPort(80);
        var port = Look("1002");

        // Assert
        Assert.Null(old);
        Assert.Equal("1002", port);
    }

    [Theory]
    [InlineData("8080")]
    [InlineData("8000-8100")]
    public void HideEarlierPorts_PortThatTheCallerGave_CountsInEveryRun(string given)
    {
        // Arrange
        _published = [new(given)];
        Start();
        Look("8080");
        Restart();

        // Act & Assert
        Assert.Equal("8080", Look("8080"));
    }

    [Fact]
    public void HideEarlierPorts_OneBindingIsGivenAndOneIsChosen_StillKnowsTheOldPort()
    {
        // Arrange
        _published = [new("8080"), Chosen];
        Start();
        Look(Open(Loopback, "8080"), Open(Everywhere, "1001"));
        Restart();

        // Act
        var early = Look(Open(Loopback, "8080"), Open(Everywhere, "1001"));
        var later = Look(Open(Loopback, "8080"), Open(Everywhere, "1002"));

        // Assert
        Assert.Null(early);
        Assert.Equal("1002", later);
    }

    [Fact]
    public void HideEarlierPorts_OnlySomeBindingsAreOpenYet_WaitsForTheOthers()
    {
        // Arrange
        _published = [Chosen, Chosen];
        Start();
        Look(Open(Loopback, "1001"), Open("::1", "1002"));
        Restart();

        // Act
        var early = Look(Open("::1", "1004"));
        var later = Look(Open(Loopback, "1003"), Open("::1", "1004"));

        // Assert
        Assert.Null(early);
        Assert.Equal("1003", later);
    }

    private static ContainerInspection.OpenPort Open(string hostIp, string hostPort) => new() { HostIp = hostIp, HostPort = hostPort };

    private void Start()
    {
        Pass(seconds: 0.1);
        _startedAt = _engineTime;
    }

    private void Stop()
    {
        Pass(seconds: 0.1);
        _finishedAt = _engineTime;
    }

    // As StartAsync does it: it looks at the container before it starts it.
    private void Restart()
    {
        Stop();
        Look();
        Start();
    }

    private void Pass(double seconds)
    {
        _engineTime += TimeSpan.FromSeconds(seconds);
        _clock.Time += TimeSpan.FromSeconds(seconds);
    }

    // The host port that is left when the engine names this one.
    private string? Look(string hostPort) => Look(Open(Everywhere, hostPort));

    private string? Look(params ContainerInspection.OpenPort[] open) => _ports.HideEarlierPorts(Inspect(open), _date).FindOpenPort(80)?.HostPort;

    // The host ports of the ports 80 and 443.
    private (string?, string?) LookAtBoth(string? http, string? https)
    {
        var inspection = LookAt(("80/tcp", http), ("443/tcp", https));
        return (inspection.FindOpenPort(80)?.HostPort, inspection.FindOpenPort(443)?.HostPort);
    }

    // The host ports of port 53.
    private (string?, string?) LookAtBothProtocols(string tcp, string udp)
    {
        var inspection = LookAt(("53/tcp", tcp), ("53/udp", udp));
        return (inspection.FindOpenPort(53)?.HostPort, inspection.FindOpenPort(53, PortProtocol.Udp)?.HostPort);
    }

    private ContainerInspection LookAt(params (string Key, string? HostPort)[] ports) => _ports.HideEarlierPorts(
        Inspect() with
        {
            HostConfig = new("bridge", ports.ToDictionary(p => p.Key, IReadOnlyList<ContainerInspection.PublishedPort>? (_) => [Chosen])),
            NetworkSettings = new(ports.ToDictionary(
                p => p.Key,
                IReadOnlyList<ContainerInspection.OpenPort>? (p) => p.HostPort is { } hostPort ? [Open(Everywhere, hostPort)] : [])),
        },
        _date);

    private ContainerInspection Inspect(params ContainerInspection.OpenPort[] open) => new()
    {
        Id = "c1",
        Name = "/db",
        State = new() { Status = ContainerStatus.Running, StartedAt = _startedAt, FinishedAt = _finishedAt },
        HostConfig = new("bridge", new Dictionary<string, IReadOnlyList<ContainerInspection.PublishedPort>?> { ["80/tcp"] = _published }),
        NetworkSettings = new(new Dictionary<string, IReadOnlyList<ContainerInspection.OpenPort>?> { ["80/tcp"] = open.Length == 0 ? null : open }),
    };
}
