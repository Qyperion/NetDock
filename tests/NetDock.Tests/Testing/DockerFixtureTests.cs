using NetDock.Containers;
using NetDock.Testing;
using NetDock.Tests.Engine;
using NetDock.Tests.Fakes;

namespace NetDock.Tests.Testing;

public sealed class DockerFixtureTests : IAsyncDisposable
{
    private readonly EngineServer _server = EngineServer.Start("tcp", async connection =>
    {
        while (await connection.ReadRequestAsync() is { } request)
            await (request switch
            {
                "GET /version" => connection.AnswerVersionAsync(),
                _ when request.Contains("/stuck?", StringComparison.Ordinal) => connection.AnswerAsync(
                    """{"message":"The device is busy"}""", "500 Internal Server Error"),
                _ => connection.AnswerAsync("[]"),
            });
    });

    private readonly List<string> _events = [];

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task InitializeAsync_Engine_IsConnectedWithTheOptionsAndGivenToStart()
    {
        // Arrange
        var log = new List<string>();
        await using var fixture = new Fixture(Options with { Log = log.Add }, async docker =>
        {
            _events.Add($"start at {docker.Host}");
            await docker.ListContainersAsync();
        });

        // Act
        await fixture.InitializeAsync();

        // Assert
        Assert.Equal(["start at 127.0.0.1"], _events);
        Assert.Contains(log, l => l.Contains("GET containers/json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DisposeAsync_OwnedResources_AreDisposedOnceAndTheLastOneFirst()
    {
        // Arrange
        var fixture = CreateFixture(own =>
        {
            own(new Resource("network", _events));
            own(new Resource("container", _events));
        });
        await fixture.InitializeAsync();

        // Act
        await fixture.DisposeAsync();
        await fixture.DisposeAsync();

        // Assert
        Assert.Equal(["container", "network"], _events);
        await Assert.ThrowsAsync<DockerException>(() => fixture.Docker!.ListContainersAsync());
    }

    // xUnit does not promise to dispose a fixture that has failed to start.
    [Fact]
    public async Task InitializeAsync_StartFails_DisposesWhatIsThereAndThrowsTheReason()
    {
        // Arrange
        var failure = new InvalidOperationException("The migration has failed.");
        var fixture = CreateFixture(own =>
        {
            own(new Resource("container", _events));
            throw failure;
        });

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.InitializeAsync().AsTask());
        await fixture.DisposeAsync();

        // Assert
        Assert.Same(failure, exception);
        Assert.Equal(["container"], _events);
        await Assert.ThrowsAsync<DockerException>(() => fixture.Docker!.ListContainersAsync());
    }

    [Fact]
    public async Task InitializeAsync_NoEngine_ThrowsTheReasonAndStartsNothing()
    {
        // Arrange
        var address = EngineServer.CreateAddress("unix");
        await using var fixture = new Fixture(new DockerEngineOptions { Endpoint = address }, _ => throw new InvalidOperationException("It has started."));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => fixture.InitializeAsync().AsTask());

        // Assert
        Assert.Contains(address.OriginalString, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisposeAsync_ResourceThatThrows_DoesNotKeepTheOthers()
    {
        // Arrange
        var failure = new InvalidOperationException("The connection is busy.");
        var fixture = CreateFixture(own =>
        {
            own(new Resource("container", _events));
            own(new Resource("connection", _events, failure));
        });
        await fixture.InitializeAsync();

        // Act
        var exception = await Assert.ThrowsAsync<AggregateException>(() => fixture.DisposeAsync().AsTask());

        // Assert
        Assert.Same(failure, Assert.Single(exception.InnerExceptions));
        Assert.Equal(["connection", "container"], _events);
    }

    [Fact]
    public async Task InitializeAsync_StartFailsAndAResourceThrows_ThrowsBothReasons()
    {
        // Arrange
        var failure = new InvalidOperationException("The migration has failed.");
        var second = new InvalidOperationException("The connection is busy.");
        var fixture = CreateFixture(own =>
        {
            own(new Resource("container", _events));
            own(new Resource("connection", _events, second));
            throw failure;
        });

        // Act
        var exception = await Assert.ThrowsAsync<AggregateException>(() => fixture.InitializeAsync().AsTask());
        // With "await using" nobody sees the first exception.
        var again = await Assert.ThrowsAsync<AggregateException>(() => fixture.DisposeAsync().AsTask());

        // Assert
        Assert.Equal([failure, second], exception.InnerExceptions);
        Assert.Equal([failure, second], again.InnerExceptions);
        Assert.Equal(["connection", "container"], _events);
    }

    // The connection has to be open until the last resource is gone, also one that a constructor has given to Own.
    [Fact]
    public async Task DisposeAsync_ResourceThatNeedsTheEngine_CanStillReachIt()
    {
        // Arrange
        var fixture = CreateFixture(_ => { });
        fixture.Add(new Resource(() => fixture.Docker!.ListContainersAsync().GetAwaiter().GetResult()));
        await fixture.InitializeAsync();

        // Act
        await fixture.DisposeAsync();

        // Assert
        Assert.Contains("GET /v1.44/containers/json", _server.Requests.Select(r => r.Split('?')[0]));
    }

    [Fact]
    public async Task DisposeAsync_ContainerThatCannotBeRemoved_Throws()
    {
        // Arrange
        var fixture = new Fixture(Options, _ => Task.CompletedTask);
        await fixture.InitializeAsync();
        fixture.Add(new DockerContainer(fixture.Docker!, "stuck", "db", isCreator: true));

        // Act
        var exception = await Assert.ThrowsAsync<AggregateException>(() => fixture.DisposeAsync().AsTask());

        // Assert
        Assert.Equal("Docker failed to remove container 'db': The device is busy", Assert.Single(exception.InnerExceptions).Message);
    }

    [Fact]
    public async Task DisposeAsync_ContainerThatCannotBeRemovedAndAHandlerForThat_ThrowsNothing()
    {
        // Arrange
        var failures = new List<string>();
        var fixture = new Fixture(Options with { CleanupFailed = e => failures.Add(e.Message) }, _ => Task.CompletedTask);
        await fixture.InitializeAsync();
        fixture.Add(new DockerContainer(fixture.Docker!, "stuck", "db", isCreator: true));

        // Act
        await fixture.DisposeAsync();

        // Assert
        Assert.Equal(["Docker failed to remove container 'db': The device is busy"], failures);
    }

    // MSTest does that when the time limit of a method with [AssemblyInitialize] is over.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeAsync_FixtureStillStarts_WaitsForItsEndAndThenDisposesEverything(bool fails)
    {
        // Arrange
        var isStarting = new TaskCompletionSource();
        var mayEnd = new TaskCompletionSource();
        Fixture? fixture = null;
        fixture = new Fixture(Options, async docker =>
        {
            fixture!.Add(new Resource("network", _events));
            isStarting.SetResult();
            await mayEnd.Task;
            await docker.ListContainersAsync();
            fixture.Add(new DockerContainer(docker, "stuck", "db", isCreator: true));
            if (fails)
                throw new InvalidOperationException("The migration has failed.");
        });
        var starting = fixture.InitializeAsync().AsTask();
        await isStarting.Task;

        // Act
        var first = fixture.DisposeAsync().AsTask();
        var second = fixture.DisposeAsync().AsTask();
        var before = _events.ToArray();
        mayEnd.SetResult();
        var exception = await Assert.ThrowsAsync<AggregateException>(() => first.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Empty(before);
        Assert.Equal(["network"], _events);
        Assert.Equal(
            [.. fails ? ["The migration has failed."] : Array.Empty<string>(), "Docker failed to remove container 'db': The device is busy"],
            exception.InnerExceptions.Select(e => e.Message));
        Assert.Same(exception, await Assert.ThrowsAsync<AggregateException>(() => second));
        Assert.Equal(fails, await Record.ExceptionAsync(() => starting) is not null);
    }

    // After a time limit nobody waits for InitializeAsync any longer, so nobody would see why the start has taken so long.
    [Fact]
    public async Task DisposeAsync_FixtureStillStartsAndFails_ThrowsTheReason()
    {
        // Arrange
        var failure = new InvalidOperationException("The migration has failed.");
        var mayFail = new TaskCompletionSource();
        var fixture = new Fixture(Options, async _ =>
        {
            await mayFail.Task;
            throw failure;
        });
        var starting = fixture.InitializeAsync().AsTask();

        // Act
        var disposing = fixture.DisposeAsync().AsTask();
        mayFail.SetResult();
        var exception = await Assert.ThrowsAsync<AggregateException>(() => disposing.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Same(failure, Assert.Single(exception.InnerExceptions));
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => starting));
    }

    // The habit of those who have written InitializeAsync themselves. Waiting for the end of the start would never end.
    [Fact]
    public async Task DisposeAsync_CalledByStartAsync_LeavesTheRestToInitializeAsync()
    {
        // Arrange
        var failure = new InvalidOperationException("The migration has failed.");
        Fixture? fixture = null;
        fixture = new Fixture(Options, async docker =>
        {
            fixture!.Add(new DockerContainer(docker, "stuck", "db", isCreator: true));
            await fixture.DisposeAsync();
            throw failure;
        });

        // Act
        var exception = await Assert.ThrowsAsync<AggregateException>(() => fixture.InitializeAsync().AsTask().WaitAsync(Eventually.Limit));

        // Assert
        Assert.Same(failure, exception.InnerExceptions[0]);
        Assert.Equal("Docker failed to remove container 'db': The device is busy", exception.InnerExceptions[1].Message);
    }

    // What StartAsync has started may dispose the fixture later, for example when a token is cancelled.
    [Fact]
    public async Task DisposeAsync_CalledByATaskOfStartAsyncAfterTheStart_DisposesEverything()
    {
        // Arrange
        var mayDispose = new TaskCompletionSource();
        var disposing = Task.CompletedTask;
        Fixture? fixture = null;
        fixture = new Fixture(Options, _ =>
        {
            fixture!.Add(new Resource("container", _events));
            disposing = Task.Run(async () =>
            {
                await mayDispose.Task;
                await fixture.DisposeAsync();
            });
            return Task.CompletedTask;
        });
        await fixture.InitializeAsync();

        // Act
        mayDispose.SetResult();
        await disposing.WaitAsync(Eventually.Limit);

        // Assert
        Assert.Equal(["container"], _events);
    }

    // A service provider disposes a fixture that a factory of its own has returned.
    [Fact]
    public async Task DisposeAsync_ResourceThatDisposesTheFixture_DoesNotWaitForItself()
    {
        // Arrange
        Fixture? fixture = null;
        fixture = CreateFixture(own =>
        {
            own(new Resource("container", _events));
            own(new Resource(() => Assert.True(fixture!.DisposeAsync().AsTask().Wait(Eventually.Limit))));
        });
        await fixture.InitializeAsync();

        // Act
        await fixture.DisposeAsync();

        // Assert
        Assert.Equal(["container"], _events);
    }

    // A host that StartAsync runs does the same, but in the task that began then.
    [Fact]
    public async Task DisposeAsync_ResourceWaitsForATaskOfStartAsyncThatDisposesTheFixture_DoesNotWaitForItself()
    {
        // Arrange
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Fixture? fixture = null;
        fixture = CreateFixture(own =>
        {
            own(new Resource("container", _events));
            var host = Task.Run(async () =>
            {
                await stop.Task;
                await fixture!.DisposeAsync();
            });
            own(new Resource(() =>
            {
                stop.SetResult();
                Assert.True(host.Wait(Eventually.Limit));
            }));
        });
        await fixture.InitializeAsync();

        // Act
        await fixture.DisposeAsync();

        // Assert
        Assert.Equal(["container"], _events);
    }

    [Fact]
    public async Task Own_AfterAFailedStart_Throws()
    {
        // Arrange
        var fixture = CreateFixture(_ => throw new InvalidOperationException("The migration has failed."));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.InitializeAsync().AsTask());

        // Act
        var exception = Assert.Throws<InvalidOperationException>(() => fixture.Add(new Resource("late", _events)));

        // Assert
        Assert.Equal("Fixture has disposed everything already, so nobody would dispose this Resource.", exception.Message);
    }

    [Fact]
    public async Task Own_BeforeTheStartAndAfterTheEnd_IsTakenAndRefused()
    {
        // Arrange
        var fixture = CreateFixture(_ => { });
        fixture.Add(new Resource("container", _events));
        await fixture.InitializeAsync();
        await fixture.DisposeAsync();

        // Act
        var exception = Assert.Throws<InvalidOperationException>(() => fixture.Add(new Resource("late", _events)));
        Assert.Throws<ArgumentNullException>("resource", () => fixture.Add(null!));

        // Assert
        Assert.Equal("Fixture has disposed everything already, so nobody would dispose this Resource.", exception.Message);
        Assert.Equal(["container"], _events);
    }

    // Two test classes that share a static fixture and run at the same time would get the containers of each other.
    [Fact]
    public async Task InitializeAsync_SecondCall_Throws()
    {
        // Arrange
        var fixture = CreateFixture(own => own(new Resource("container", _events)));
        await fixture.InitializeAsync();

        // Act
        var started = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.InitializeAsync().AsTask());
        var before = _events.ToArray();
        await fixture.DisposeAsync();
        var disposed = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.InitializeAsync().AsTask());

        // Assert
        Assert.Equal("Fixture has been started before, and it starts only once.", started.Message);
        Assert.Equal("Fixture has been disposed before, and it starts only once.", disposed.Message);
        Assert.Empty(before);
        Assert.Equal(["container"], _events);
    }

    [Fact]
    public async Task Own_SeveralThreads_KeepsEverything()
    {
        // Arrange
        var disposed = 0;
        var fixture = CreateFixture(own => Parallel.For(0, 1000, _ => own(new Resource(() => Interlocked.Increment(ref disposed)))));
        await fixture.InitializeAsync();

        // Act
        await fixture.DisposeAsync();

        // Assert
        Assert.Equal(1000, disposed);
    }

    // xUnit v3 finds the two methods through its interface, which the derived class names.
    [Fact]
    public async Task DerivedClass_LifetimeOfXunit_IsImplementedByTheInheritedMethods()
    {
        // Arrange
        IAsyncLifetime fixture = CreateFixture(own => own(new Resource("container", _events)));

        // Act
        await fixture.InitializeAsync();
        await fixture.DisposeAsync();

        // Assert
        Assert.Equal(["container"], _events);
    }

    private DockerEngineOptions Options => new() { Endpoint = _server.Address };

    private Fixture CreateFixture(Action<Action<IAsyncDisposable>> start) => new(Options, start);

    private sealed class Fixture : DockerFixture, IAsyncLifetime
    {
        private readonly Func<DockerEngine, Task> _start;

        public Fixture(DockerEngineOptions options, Func<DockerEngine, Task> start)
            : base(options) => _start = start;

        public Fixture(DockerEngineOptions options, Action<Action<IAsyncDisposable>> start)
            : base(options) => _start = _ =>
            {
                start(r => Assert.Same(r, Own(r)));
                return Task.CompletedTask;
            };

        public DockerEngine? Docker { get; private set; }

        public void Add(IAsyncDisposable resource) => Own(resource);

        protected override Task StartAsync(DockerEngine docker)
        {
            Docker = docker;
            return _start(docker);
        }
    }

    private sealed class Resource(Action dispose, Exception? failure = null) : IAsyncDisposable
    {
        public Resource(string name, List<string> events, Exception? failure = null)
            : this(() => events.Add(name), failure)
        {
        }

        public ValueTask DisposeAsync()
        {
            dispose();
            return failure is null ? ValueTask.CompletedTask : ValueTask.FromException(failure);
        }
    }
}
