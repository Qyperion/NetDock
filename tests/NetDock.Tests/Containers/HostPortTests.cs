using NetDock.Containers;
using NetDock.Tests.Fakes;

using System.Net;
using System.Text.Json;

namespace NetDock.Tests.Containers;

public sealed class HostPortTests
{
    private const string Inspect = "GET containers/c1/json";
    private const string Start = "POST containers/c1/start";

    // Docker chooses the host port.
    private const string Published = """{"80/tcp":[{"HostIp":"","HostPort":""}]}""";

    private const string NoPortIsOpen =
        "Docker has opened no host port for it. An internal network opens none, and neither does Docker Desktop when another container has the port.";

    private readonly FakeEngineHandler _handler = new();
    private readonly DockerContainer _container;

    public HostPortTests()
    {
        _handler.Answer(HttpMethod.Post, "containers/c1/start", HttpStatusCode.NoContent);
        _container = new DockerContainer(_handler.CreateEngine(), "c1", "db");
    }

    [Fact]
    public async Task GetHostEndpointAsync_PublishedPort_ReturnsItsHostPort()
    {
        // Arrange
        Answer(FakeEngineHandler.Inspection(
            openPorts: """{"80/tcp":[{"HostIp":"0.0.0.0","HostPort":"32768"},{"HostIp":"::","HostPort":"32769"}],"443/tcp":null}"""));

        // Act
        var port = (await _container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32768, port);
    }

    [Fact]
    public async Task GetHostEndpointAsync_SamePortForBothProtocols_IsThatOfTheProtocolAskedFor()
    {
        // Arrange
        Answer(FakeEngineHandler.Inspection(
            openPorts: """{"53/tcp":[{"HostIp":"0.0.0.0","HostPort":"32768"}],"53/udp":[{"HostIp":"0.0.0.0","HostPort":"32769"}]}"""));

        // Act
        int[] ports =
        [
            (await _container.GetHostEndpointAsync(53)).Port,
            (await _container.GetHostEndpointAsync(53, PortProtocol.Tcp)).Port,
            (await _container.GetHostEndpointAsync(53, PortProtocol.Udp)).Port,
        ];

        // Assert
        Assert.Equal([32768, 32768, 32769], ports);
    }

    [Theory]
    [InlineData("""{"443/tcp":null}""")]
    [InlineData("""{"443/tcp":[]}""")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task GetHostEndpointAsync_PortIsNotPublished_Throws(string ports)
    {
        // Arrange: many images expose their ports, and that alone opens none.
        Answer(FakeEngineHandler.Inspection(openPorts: ports, exposedPorts: """{"443/tcp":{}}"""));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _container.GetHostEndpointAsync(443));

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.Equal("Container 'db' is Running and has no host port for 443/tcp. It publishes no ports.", exception.Message);
    }

    [Theory]
    [InlineData("""{"Status":"running"}""", "is Running")]
    [InlineData("""{"Status":"exited","ExitCode":3}""", "is Exited with exit code 3")]
    public async Task GetHostEndpointAsync_PortIsNotPublished_TellsTheStateAndThePublishedPorts(string state, string expected)
    {
        // Arrange
        Answer(FakeEngineHandler.Inspection(state, publishedPorts: """{"80/tcp":[{"HostIp":"","HostPort":""}],"53/udp":null}"""));

        // Act
        var tcp = await Assert.ThrowsAsync<DockerException>(() => _container.GetHostEndpointAsync(53));
        var udp = await Assert.ThrowsAsync<DockerException>(() => _container.GetHostEndpointAsync(80, PortProtocol.Udp));

        // Assert
        Assert.StartsWith(
            $"Container 'db' {expected} and has no host port for 53/tcp. It publishes 80/tcp, 53/udp.", tcp.Message, StringComparison.Ordinal);
        Assert.StartsWith(
            $"Container 'db' {expected} and has no host port for 80/udp. It publishes 80/tcp, 53/udp.", udp.Message, StringComparison.Ordinal);
    }

    // A database needs its address before its wait, so this can be the first call that learns of a failed start.
    [Fact]
    public async Task GetHostEndpointAsync_ContainerHasEnded_TellsWhy()
    {
        // Arrange
        var fake = new FakeContainer { LogEnd = ["Starting", "missing DB_HOST"] };
        fake.Exit(3);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => fake.Container.GetHostEndpointAsync(80));

        // Assert
        Assert.Equal(
            """
            Container 'db' is Exited with exit code 3, so 80/tcp is not open on the host.
            State: Exited, exit code 3
            End of its log:
            Starting
            missing DB_HOST
            """.ReplaceLineEndings("\n"),
            exception.Message);
    }

    [Theory]
    [InlineData("created", FakeContainer.Never, "was never started")]
    [InlineData("paused", "2026-05-01T10:00:02Z", "is Paused")]
    public async Task GetHostEndpointAsync_ContainerWithThePublishedPortDoesNotRun_SaysThatAndNotThatThePortIsMissing(
        string status, string startedAt, string expected)
    {
        // Arrange
        Answer(FakeEngineHandler.Inspection($$"""{"Status":"{{status}}","StartedAt":"{{startedAt}}"}""", publishedPorts: Published));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _container.GetHostEndpointAsync(80));

        // Assert
        Assert.Equal($"Container 'db' {expected}, so 80/tcp is not open on the host.", exception.Message);
    }

    // A network that is created with --internal opens no ports on the host.
    [Theory]
    [InlineData(80, PortProtocol.Tcp, "80/tcp")]
    [InlineData(53, PortProtocol.Udp, "53/udp")]
    public async Task GetHostEndpointAsync_PublishedPortIsNotOpen_ThrowsAtOnceAndSaysWhy(int containerPort, PortProtocol protocol, string port)
    {
        // Arrange
        Answer(FakeEngineHandler.Inspection(openPorts: $$"""{"{{port}}":[]}""", publishedPorts: $$"""{"{{port}}":[{"HostIp":"","HostPort":""}]}"""));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _container.GetHostEndpointAsync(containerPort, protocol));

        // Assert
        Assert.Null(exception.StatusCode);
        Assert.Equal($"Container 'db' is Running and publishes {port}, but {NoPortIsOpen}", exception.Message);
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task GetHostEndpointAsync_DockerDesktopNeverOpensThePublishedPort_GivesUpAfterHalfAMinute()
    {
        // Arrange
        var clock = new FakeClock();
        var container = new DockerContainer(_handler.CreateEngine(isDockerDesktop: true, clock: clock), "c1", "db");
        AnswerAt(clock, _ => null);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.GetHostEndpointAsync(80));

        // Assert
        Assert.Equal($"Container 'db' is Running and publishes 80/tcp, but {NoPortIsOpen}", exception.Message);
        Assert.InRange(clock.Time, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(32));
    }

    [Fact]
    public async Task GetHostEndpointAsync_DockerDesktopOpensThePublishedPortLate_ReturnsIt()
    {
        // Arrange
        var clock = new FakeClock();
        var container = new DockerContainer(_handler.CreateEngine(isDockerDesktop: true, clock: clock), "c1", "db");
        AnswerAt(clock, time => time < TimeSpan.FromSeconds(30) ? null : 32768);

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32768, port);
        Assert.InRange(clock.Time, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(31));
    }

    [Theory]
    [InlineData("npipe:////./pipe/docker_engine", "", "localhost")]
    [InlineData("npipe:////./pipe/docker_engine", "0.0.0.0 ::", "localhost")]
    [InlineData("npipe:////./pipe/docker_engine", ":: 0.0.0.0", "localhost")]
    [InlineData("npipe:////./pipe/docker_engine", "0.0.0.0", "127.0.0.1")]
    [InlineData("npipe:////./pipe/docker_engine", "::", "[::1]")]
    [InlineData("npipe:////./pipe/docker_engine", "127.0.0.1", "127.0.0.1")]
    [InlineData("npipe:////./pipe/docker_engine", "::1", "[::1]")]
    [InlineData("tcp://localhost:2375", "0.0.0.0 ::", "localhost")]
    [InlineData("tcp://localhost:2375", "0.0.0.0", "127.0.0.1")]
    [InlineData("tcp://localhost:2375", "::", "[::1]")]
    [InlineData("tcp://127.0.0.1:2375", "0.0.0.0 ::", "127.0.0.1")]
    [InlineData("tcp://127.0.0.1:2375", "0.0.0.0", "127.0.0.1")]
    [InlineData("tcp://127.0.0.1:2375", "::", "[::1]")]
    [InlineData("tcp://[::1]:2375", "0.0.0.0 ::", "[::1]")]
    [InlineData("tcp://[::1]:2375", "0.0.0.0", "127.0.0.1")]
    [InlineData("tcp://[::1]:2375", "::", "[::1]")]
    [InlineData("tcp://192.0.2.7:2375", "0.0.0.0", "192.0.2.7")]
    [InlineData("tcp://192.0.2.7:2375", "::", "192.0.2.7")]
    [InlineData("tcp://192.0.2.7:2375", "192.0.2.8", "192.0.2.8")]
    [InlineData("tcp://[2001:db8::7]:2375", "0.0.0.0", "[2001:db8::7]")]
    [InlineData("tcp://docker.example:2375", "0.0.0.0", "docker.example")]
    [InlineData("tcp://docker.example:2375", "::", "docker.example")]
    public async Task GetHostEndpointAsync_AddressesOfTheEngineAndOfThePort_TellWhereToConnect(string engine, string hostIps, string host)
    {
        // Arrange
        var bindings = hostIps.Split(' ').Select(a => $$"""{"HostIp":"{{a}}","HostPort":"32768"}""");
        Answer(FakeEngineHandler.Inspection(openPorts: $$"""{"80/tcp":[{{string.Join(',', bindings)}}]}"""));
        var container = new DockerContainer(_handler.CreateEngine(address: engine), "c1", "db");

        // Act
        var endpoint = await container.GetHostEndpointAsync(80);

        // Assert
        Assert.Equal(new HostEndpoint(host, 32768), endpoint);
        Assert.Equal($"{host}:32768", endpoint.ToString());
        Assert.Equal(host, new Uri($"http://{endpoint}/").Host);
    }

    // Old engines may do that.
    [Fact]
    public async Task GetHostEndpointAsync_EachFamilyHasItsOwnHostPort_LeadsToTheRightFamily()
    {
        // Arrange
        Answer(FakeEngineHandler.Inspection(
            openPorts: """{"80/tcp":[{"HostIp":"::","HostPort":"32768"},{"HostIp":"0.0.0.0","HostPort":"32769"}]}"""));

        // Act
        var endpoint = await _container.GetHostEndpointAsync(80);

        // Assert
        Assert.Equal(new HostEndpoint("127.0.0.1", 32769), endpoint);
    }

    // The run before ended at 10:00:02, and this object knows nothing about it.
    [Theory]
    [InlineData("Fri, 01 May 2026 10:00:12 GMT", true)]
    [InlineData("Fri, 01 May 2026 10:00:11 GMT", false)]
    [InlineData("Mon, 01 Jan 0001 00:00:00 GMT", false)]
    [InlineData("no date", false)]
    [InlineData(null, false)]
    public async Task GetHostEndpointAsync_ContainerWasRestartedByOthers_WaitsOnlyIfThePortMayBeAnOldOne(string? date, bool isAtOnce)
    {
        // Arrange
        var clock = new FakeClock();
        var container = new DockerContainer(_handler.CreateEngine(isDockerDesktop: true, clock: clock), "c1", "db");
        Answer(Inspection(startedAt: 3, 32768, finishedAt: 2), date);

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32768, port);
        Assert.Equal(isAtOnce, clock.Time == TimeSpan.Zero);
        Assert.Equal(isAtOnce, _handler.Requests.Count == 1);
    }

    // The wait begins before the answer that shows the end of the run before.
    [Fact]
    public async Task GetHostEndpointAsync_FirstAnswerTakesAMoment_StillWaitsUntilThePortCounts()
    {
        // Arrange
        var clock = new FakeClock();
        var container = new DockerContainer(_handler.CreateEngine(isDockerDesktop: true, clock: clock), "c1", "db");
        _handler.Answer(HttpMethod.Get, "containers/c1/json", (_, _) =>
        {
            clock.Time += TimeSpan.FromSeconds(0.1);
            return Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.OK, Inspection(startedAt: 3, 32768, finishedAt: 2)));
        });
        Answer(startedAt: 3, 32768, finishedAt: 2);

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32768, port);
    }

    [Fact]
    public async Task GetHostEndpointAsync_FoundContainerIsStartedAgain_BelievesItsNewPortAtOnce()
    {
        // Arrange: when it is found, the end of an earlier run is ten seconds ago.
        Answer(Inspection(startedAt: 3, 32768, finishedAt: 2), "Fri, 01 May 2026 10:00:12 GMT");
        Answer(startedAt: 3, null, finishedAt: 4);
        Answer(startedAt: 5, 32769, finishedAt: 4);
        var container = await _handler.CreateEngine(isDockerDesktop: true, clock: new FakeClock()).GetContainerAsync("c1");
        await container.StartAsync();

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32769, port);
        Assert.Equal([Inspect, Inspect, Start, Inspect], _handler.Requests.Select(r => r.ToString()));
    }

    [Fact]
    public async Task GetHostEndpointAsync_ContainerOfAnEarlierRunIsStartedAgain_BelievesItsNewPortAtOnce()
    {
        // Arrange: as above.
        var options = new ContainerOptions { Image = "redis:alpine", Name = "db", Ports = [new PortBinding(80)] };
        var labels = await GetOrCreateContainerTests.LabelsOfAsync(options);
        Answer(
            Inspection(startedAt: 3, 32768, finishedAt: 2).Replace("\"Config\": {", $"\"Image\": \"sha256:1\", \"Config\": {{ \"Labels\": {labels}, "),
            "Fri, 01 May 2026 10:00:12 GMT");
        Answer(startedAt: 3, null, finishedAt: 4);
        Answer(startedAt: 5, 32769, finishedAt: 4);
        _handler
            .Answer(HttpMethod.Post, "containers/create", HttpStatusCode.Conflict, """{"message":"The name is already in use by container c1"}""")
            .Answer(HttpMethod.Get, "containers/json", HttpStatusCode.OK, """[{"Id":"c1","Names":["/db"],"Image":"redis:alpine","State":"running"}]""")
            .Answer(HttpMethod.Get, "images/redis:alpine/json", HttpStatusCode.OK, """{"Id":"sha256:1"}""");
        var container = await _handler.CreateEngine(isDockerDesktop: true, clock: new FakeClock()).GetOrCreateContainerAsync(options);
        await container.StartAsync();

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32769, port);
        Assert.Equal([Inspect, Inspect, Start, Inspect], _handler.Requests.Select(r => r.ToString()).Where(r => r is Inspect or Start));
    }

    // The engine counts from zero again when somebody else than the restart policy starts the container, so a count of one does not
    // mean that this is the second run.
    [Fact]
    public async Task GetHostEndpointAsync_SomebodyElseAndTheRestartPolicyStartedTheFoundContainerAgain_WaitsForItsNewPort()
    {
        // Arrange
        var clock = new FakeClock();
        Answer(startedAt: 1, 32768);
        _handler.Answer(HttpMethod.Get, "containers/c1/json", (_, _) => Task.FromResult(FakeEngineHandler.CreateResponse(
            HttpStatusCode.OK,
            Inspection(startedAt: 5, hostPort: clock.Time < TimeSpan.FromSeconds(4) ? 32769 : 32770, finishedAt: 4, restartCount: 1))));
        var container = await _handler.CreateEngine(isDockerDesktop: true, clock: clock).GetContainerAsync("c1");

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32770, port);
    }

    // As with docker run -P. The engine does not say so in the ports that were asked for.
    [Fact]
    public async Task GetHostEndpointAsync_AllExposedPortsArePublished_CountsThemAsPublished()
    {
        // Arrange
        Answer(FakeEngineHandler.Inspection(exposedPorts: """{"80/tcp":{},"53/udp":{}}""", publishAll: true));

        // Act
        var closed = await Assert.ThrowsAsync<DockerException>(() => _container.GetHostEndpointAsync(80));
        var other = await Assert.ThrowsAsync<DockerException>(() => _container.GetHostEndpointAsync(81));

        // Assert
        Assert.Equal($"Container 'db' is Running and publishes 80/tcp, but {NoPortIsOpen}", closed.Message);
        Assert.Equal("Container 'db' is Running and has no host port for 81/tcp. It publishes 80/tcp, 53/udp.", other.Message);
    }

    [Fact]
    public async Task GetHostEndpointAsync_OpenPortThatNobodyAskedFor_IsPublishedAndWaitedFor()
    {
        // Arrange
        var clock = new FakeClock();
        var container = new DockerContainer(_handler.CreateEngine(isDockerDesktop: true, clock: clock), "c1", "db");
        Answer(Inspection(startedAt: 3, 32768, finishedAt: 2, published: "{}"));

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.GetHostEndpointAsync(81));

        // Assert
        Assert.Equal(32768, port);
        Assert.InRange(clock.Time, ChosenPorts.LongestDelay, ChosenPorts.LongestDelay + TimeSpan.FromSeconds(1));
        Assert.Equal("Container 'db' is Running and has no host port for 81/tcp. It publishes 80/tcp.", exception.Message);
    }

    [Fact]
    public async Task GetHostEndpointAsync_DockerDesktopStillNamesThePortOfTheRunBefore_AsksAgainUntilThereIsANewOne()
    {
        // Arrange
        var container = new DockerContainer(_handler.CreateEngine(isDockerDesktop: true), "c1", "db");
        Answer(startedAt: 1, 32768);
        Answer(startedAt: 1, null, finishedAt: 2);
        Answer(startedAt: 3, 32768, finishedAt: 2);
        Answer(startedAt: 3, null, finishedAt: 2);
        Answer(startedAt: 3, 32769, finishedAt: 2);
        await container.GetHostEndpointAsync(80);
        await container.StartAsync();

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32769, port);
        Assert.Equal([Inspect, Inspect, Start, Inspect, Inspect, Inspect], _handler.Requests.Select(r => r.ToString()));
    }

    // In a Compose project, for example, every test gets an object of its own for the same container.
    [Fact]
    public async Task GetHostEndpointAsync_AnotherObjectHasSeenTheRunsBefore_BelievesTheNewPortAtOnce()
    {
        // Arrange
        var clock = new FakeClock();
        var engine = _handler.CreateEngine(isDockerDesktop: true, clock: clock);
        Answer(startedAt: 1, 32768);
        Answer(startedAt: 1, null, finishedAt: 2);
        Answer(startedAt: 3, 32769, finishedAt: 2);
        var first = new DockerContainer(engine, "c1", "db");
        await first.GetHostEndpointAsync(80);
        await first.StartAsync();

        // Act
        var port = (await new DockerContainer(engine, "c1", "db").GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32769, port);
        Assert.Equal(TimeSpan.Zero, clock.Time);
    }

    // On a machine with far too much to do it took the old port back after 13 seconds and opened the new one after 23.
    [Fact]
    public async Task GetHostEndpointAsync_DockerDesktopIsVeryLate_WaitsForTheNewPort()
    {
        // Arrange
        var clock = new FakeClock();
        var container = new DockerContainer(_handler.CreateEngine(isDockerDesktop: true, clock: clock), "c1", "db");
        Answer(startedAt: 1, 32768);
        Answer(startedAt: 1, null, finishedAt: 2);
        _handler.Answer(HttpMethod.Get, "containers/c1/json", (_, _) => Task.FromResult(FakeEngineHandler.CreateResponse(
            HttpStatusCode.OK,
            Inspection(startedAt: 3, hostPort: clock.Time.TotalSeconds switch { < 13 => 32768, < 23 => null, _ => 32769 }, finishedAt: 2))));
        await container.GetHostEndpointAsync(80);
        await container.StartAsync();

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32769, port);
    }

    [Fact]
    public async Task GetHostEndpointAsync_LongAfterTheEndOfTheRunBefore_ItsPortCountsAgain()
    {
        // Arrange
        var clock = new FakeClock();
        var container = new DockerContainer(_handler.CreateEngine(isDockerDesktop: true, clock: clock), "c1", "db");
        Answer(startedAt: 1, 32768);
        Answer(startedAt: 1, null, finishedAt: 2);
        Answer(startedAt: 3, 32768, finishedAt: 2);
        await container.GetHostEndpointAsync(80);
        await container.StartAsync();
        clock.Time += ChosenPorts.LongestDelayOfKnownPort;

        // Act
        var port = (await container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32768, port);
        Assert.Equal([Inspect, Inspect, Start, Inspect], _handler.Requests.Select(r => r.ToString()));
    }

    [Fact]
    public async Task GetHostEndpointAsync_EngineWithoutDockerDesktop_IsAlwaysRight()
    {
        // Arrange
        Answer(startedAt: 1, 32768);
        Answer(startedAt: 3, 32768, finishedAt: 2);
        await _container.GetHostEndpointAsync(80);
        await _container.StartAsync();

        // Act
        var port = (await _container.GetHostEndpointAsync(80)).Port;

        // Assert
        Assert.Equal(32768, port);
        Assert.Equal([Inspect, Start, Inspect], _handler.Requests.Select(r => r.ToString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartAsync_ContainerIsGone_FailsWithTheSameMessageOnEveryEngine(bool isDockerDesktop)
    {
        // Arrange
        const string Gone = """{"message":"No such container: c2"}""";
        _handler
            .Answer(HttpMethod.Get, "containers/c2/json", HttpStatusCode.NotFound, Gone)
            .Answer(HttpMethod.Post, "containers/c2/start", HttpStatusCode.NotFound, Gone);
        var container = new DockerContainer(_handler.CreateEngine(isDockerDesktop: isDockerDesktop), "c2", "db");

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => container.StartAsync());

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Docker failed to start container 'db': No such container: c2", exception.Message);
    }

    [Theory]
    [InlineData("""{"HostIp":"0.0.0.0","HostPort":"32768"}""", """{"HostIp":"127.0.0.1","HostPort":"8080"}""")]
    [InlineData("""{"HostIp":"127.0.0.1","HostPort":"32768"}""", """{"HostIp":"::1","HostPort":"8080"}""")]
    [InlineData("""{"HostIp":"127.0.0.1","HostPort":"32768"}""", """{"HostIp":"127.0.0.2","HostPort":"8080"}""")]
    [InlineData("""{"HostIp":"0.0.0.0","HostPort":"32768"}""", """{"HostIp":"::","HostPort":""}""")]
    [InlineData("""{"HostIp":"::","HostPort":"32768"}""", """{"HostIp":"0.0.0.0","HostPort":""}""")]
    public async Task GetHostEndpointAsync_SeveralBindings_IsTheSameInEveryOrder(string right, string other)
    {
        // Arrange
        Answer(FakeEngineHandler.Inspection(openPorts: $$"""{"80/tcp":[{{right}},{{other}}]}"""));
        Answer(FakeEngineHandler.Inspection(openPorts: $$"""{"80/tcp":[{{other}},{{right}}]}"""));

        // Act
        int[] ports = [(await _container.GetHostEndpointAsync(80)).Port, (await _container.GetHostEndpointAsync(80)).Port];

        // Assert
        Assert.Equal([32768, 32768], ports);
    }

    [Theory]
    [InlineData("host")]
    [InlineData("none")]
    public async Task GetHostEndpointAsync_NetworkInWhichDockerIgnoresPorts_ThrowsAtOnce(string network)
    {
        // Arrange
        Answer(FakeEngineHandler.Inspection(publishedPorts: """{"80/tcp":[{"HostPort":"8080"}]}""", network: network));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => _container.GetHostEndpointAsync(80));

        // Assert
        Assert.Equal("Container 'db' is Running and has no host port for 80/tcp. It publishes no ports.", exception.Message);
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public void FindOpenPort_NetworkThatOpensNoPortsOnTheHost_IsNull()
    {
        // Arrange
        var json = FakeEngineHandler.Inspection(openPorts: """{"80/tcp":[{"HostIp":"0.0.0.0","HostPort":""}]}""");

        // Act
        var inspection = JsonSerializer.Deserialize(json, ContainerJsonContext.Default.ContainerInspection)!;

        // Assert
        Assert.Null(inspection.FindOpenPort(80));
    }

    private void Answer(string inspection, string? date = null) => _handler.Answer(HttpMethod.Get, "containers/c1/json", (_, _) =>
    {
        var answer = FakeEngineHandler.CreateResponse(HttpStatusCode.OK, inspection);
        if (date is not null)
            answer.Headers.TryAddWithoutValidation("Date", date);

        return Task.FromResult(answer);
    });

    // Port 80 is published, and its host port depends on the time.
    private void AnswerAt(FakeClock clock, Func<TimeSpan, int?> hostPort) =>
        _handler.Answer(HttpMethod.Get, "containers/c1/json", (_, _) => clock.Time < TimeSpan.FromMinutes(1)
            ? Task.FromResult(FakeEngineHandler.CreateResponse(
                HttpStatusCode.OK, FakeEngineHandler.Inspection(openPorts: OpenPorts(hostPort(clock.Time)), publishedPorts: Published)))
            : throw new InvalidOperationException("The wait does not end."));

    // The times are seconds of the engine. Port 80 is published.
    private void Answer(int startedAt, int? hostPort, int? finishedAt = null) => Answer(Inspection(startedAt, hostPort, finishedAt));

    private static string Inspection(int startedAt, int? hostPort, int? finishedAt, string published = Published, int restartCount = 0)
    {
        var finished = finishedAt is null ? "0001-01-01T00:00:00Z" : $"2026-05-01T10:00:0{finishedAt}Z";
        return FakeEngineHandler.Inspection(
            $$"""{"Status":"running","StartedAt":"2026-05-01T10:00:0{{startedAt}}Z","FinishedAt":"{{finished}}"}""",
            OpenPorts(hostPort),
            published,
            restartCount: restartCount);
    }

    private static string OpenPorts(int? hostPort) => hostPort is null ? "{}" : $$"""{"80/tcp":[{"HostIp":"0.0.0.0","HostPort":"{{hostPort}}"}]}""";
}
