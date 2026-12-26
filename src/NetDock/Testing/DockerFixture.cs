namespace NetDock.Testing;

/// <summary>What many tests share, for example one container: it starts once before them and is removed after them.</summary>
/// <remarks>
/// <para>Derive a class from this one and create what the tests need in <see cref="StartAsync"/>. The test framework has to call
/// <see cref="InitializeAsync"/> before the first test and <see cref="DisposeAsync"/> after the last one. xUnit v3 does that by itself
/// for a fixture whose class also names <c>IAsyncLifetime</c>: the two methods are those of this interface. In other frameworks two
/// methods of your own call them.</para>
/// <para>This class does not depend on a test framework, so it also works with others and with their next versions.</para>
/// </remarks>
public abstract class DockerFixture : IAsyncDisposable
{
    private readonly DockerEngineOptions _options;
    private readonly Lock _sync = new();
    private readonly List<IAsyncDisposable> _owned = [];
    private readonly List<Exception> _failures = [];
    // True in StartAsync, in the disposal of a resource, and in everything that these two have begun.
    private readonly AsyncLocal<bool> _isOwnFlow = new();
    private Task? _start;
    private Task? _disposal;
    private Exception? _startFailure;
    private bool _isReleased;

    /// <param name="options">How to connect, for example with a <see cref="DockerEngineOptions.Log"/>. Null for the defaults.</param>
    protected DockerFixture(DockerEngineOptions? options = null)
    {
        _options = options ?? new DockerEngineOptions();
        if (_options.CleanupFailed is null)
            _options = _options with { CleanupFailed = AddFailure };
    }

    /// <summary>Connects to the engine and calls <see cref="StartAsync"/>. If that fails, disposes what is there by then. A fixture
    /// starts only once.</summary>
    /// <exception cref="InvalidOperationException">The fixture has been started or disposed before.</exception>
    /// <exception cref="DockerException">There is no connection to the engine. The other exceptions are those of
    /// <see cref="DockerEngine.ConnectAsync(DockerEngineOptions?, CancellationToken)"/> and of <see cref="StartAsync"/>.</exception>
    /// <exception cref="AggregateException">After a failed start something could not be removed. The reason for the failed start comes
    /// first.</exception>
    public async ValueTask InitializeAsync()
    {
        lock (_sync)
        {
            if (_start is not null || _disposal is not null)
                throw new InvalidOperationException($"{GetType().Name} has been {(_disposal is null ? "started" : "disposed")} before, and it starts only once.");

            _start = RunAsync(ConnectAndStartAsync);
        }

        await _start.ConfigureAwait(false);
    }

    /// <summary>Disposes everything that <see cref="Own"/> got, the last one first, and closes the connection.</summary>
    /// <remarks>If <see cref="StartAsync"/> has not ended yet, for example when a test framework calls this after a time limit, waits
    /// for its end first. A call from <see cref="StartAsync"/> itself does nothing: when the start fails, the fixture disposes
    /// everything anyway.</remarks>
    /// <exception cref="AggregateException">Something could not be removed, and the options of the constructor have no
    /// <see cref="DockerEngineOptions.CleanupFailed"/> for that. Or a resource of your own threw, or <see cref="StartAsync"/> failed
    /// while this waited for its end. The rest is disposed all the same. The reason for a failed start comes first.</exception>
    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        lock (_sync)
        {
            var isStarting = _start is { IsCompleted: false };
            // StartAsync or a resource that is just disposed has called this. It would wait for itself, and the rest is disposed anyway.
            if (_isOwnFlow.Value && (isStarting || _disposal is { IsCompleted: false }))
                return;

            _disposal ??= RunAsync(() => WaitAndReleaseAsync(isStarting));
        }

        await _disposal.ConfigureAwait(false);
    }

    /// <summary>Creates and starts what the tests need, and waits until it works.</summary>
    /// <remarks>To start several containers at the same time, give each one to <see cref="Own"/> in a task of its own, and await the
    /// tasks with <see cref="Task.WhenAll(IEnumerable{Task})"/>. It waits for all of them, also when one fails, and only then does this
    /// fixture remove the containers.</remarks>
    /// <param name="docker">The connection. It stays open until the fixture is disposed.</param>
    protected abstract Task StartAsync(DockerEngine docker);

    /// <summary>Disposes something together with this fixture, for example a container. The last one is disposed first, so create a
    /// network before its containers.</summary>
    /// <remarks>What has only <see cref="IDisposable.Dispose"/> needs a small class with <see cref="IAsyncDisposable.DisposeAsync"/>
    /// around it. A <c>Dispose</c> of the fixture itself is not enough: not every test framework calls it in addition to
    /// <see cref="DisposeAsync"/>.</remarks>
    /// <typeparam name="T">The type of the resource.</typeparam>
    /// <param name="resource">What the connection of this fixture has created, such as a container, a network, a volume, an image or a
    /// Compose project, or a resource of your own.</param>
    /// <returns><paramref name="resource"/> itself.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="resource"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The fixture has disposed everything already, after its end or after a failed start, so
    /// nobody would dispose the resource.</exception>
    protected T Own<T>(T resource)
        where T : IAsyncDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        lock (_sync)
        {
            if (_isReleased)
                throw new InvalidOperationException($"{GetType().Name} has disposed everything already, so nobody would dispose this {resource.GetType().Name}.");

            _owned.Add(resource);
        }

        return resource;
    }

    private async Task RunAsync(Func<Task> action)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        _isOwnFlow.Value = true;
        await action().ConfigureAwait(false);
    }

    private async Task ConnectAndStartAsync()
    {
        try
        {
            var docker = await DockerEngine.ConnectAsync(_options).ConfigureAwait(false);
            // It is disposed last, also after what a constructor has given to Own.
            lock (_sync)
                _owned.Insert(0, docker);

            await StartAsync(docker).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _startFailure = exception;
            // Not every test framework disposes a fixture that has failed to start.
            var failures = await ReleaseAsync().ConfigureAwait(false);
            if (failures.Length > 0)
                throw new AggregateException([exception, .. failures]);

            throw;
        }
    }

    private async Task WaitAndReleaseAsync(bool isStarting)
    {
        if (_start is not null)
            await _start.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        var failures = await ReleaseAsync().ConfigureAwait(false);
        // After a time limit nobody waits for InitializeAsync any longer, and in "await using" this exception hides the first one.
        if (_startFailure is not null && (isStarting || failures.Length > 0))
            failures = [_startFailure, .. failures];

        if (failures.Length > 0)
            throw new AggregateException(failures);
    }

    // Returns all failures so far, also those of an earlier call.
    private async Task<Exception[]> ReleaseAsync()
    {
        while (TakeLast() is { } resource)
        {
            try
            {
                await resource.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                AddFailure(exception);
            }
        }

        lock (_sync)
            return [.. _failures];
    }

    private IAsyncDisposable? TakeLast()
    {
        lock (_sync)
        {
            _isReleased = _owned.Count == 0;
            if (_isReleased)
                return null;

            var resource = _owned[^1];
            _owned.RemoveAt(_owned.Count - 1);
            return resource;
        }
    }

    private void AddFailure(Exception exception)
    {
        lock (_sync)
            _failures.Add(exception);
    }
}
