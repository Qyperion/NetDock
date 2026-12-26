namespace NetDock.Images;

/// <summary>Gives the callers that want one image at the same time one pull.</summary>
/// <param name="pull">Pulls an image and ends soon after its token is cancelled.</param>
internal sealed class SharedPulls(Func<string, CancellationToken, Task> pull)
{
    private readonly Lock _sync = new();
    private readonly Dictionary<string, SharedPull> _running = [];

    /// <summary>Waits for the running pull of the image, or starts one. A pull that has ended, also one that failed, is not
    /// remembered.</summary>
    /// <remarks>Cancelling ends only this wait. The last caller that leaves stops the pull and waits until it has
    /// ended.</remarks>
    public async Task PullAsync(string image, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var shared = Join(image);
        try
        {
            await shared.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (Leave(image, shared))
            {
                shared.Cancellation.Cancel();
                await shared.Completion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            throw;
        }
    }

    private SharedPull Join(string image)
    {
        lock (_sync)
        {
            if (!_running.TryGetValue(image, out var shared))
            {
                _running[image] = shared = new SharedPull();
                // On another thread: starting a process takes a while, and callers for other images wait for the lock.
                shared.Completion = Task.Run(() => RunAsync(image, shared));
            }

            shared.Callers++;
            return shared;
        }
    }

    // Tells whether nobody waits for the pull any more. The next caller then gets a new one.
    private bool Leave(string image, SharedPull shared)
    {
        lock (_sync)
        {
            if (--shared.Callers > 0)
                return false;

            Forget(image, shared);
            return true;
        }
    }

    private async Task RunAsync(string image, SharedPull shared)
    {
        try
        {
            await pull(image, shared.Cancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            // Before the callers learn the result, so nobody joins a pull that has ended.
            lock (_sync)
                Forget(image, shared);
        }
    }

    // An abandoned pull may end when a new one for the image already runs.
    private void Forget(string image, SharedPull shared)
    {
        if (_running.GetValueOrDefault(image) == shared)
            _running.Remove(image);
    }

    private sealed class SharedPull
    {
        public CancellationTokenSource Cancellation { get; } = new();

        public Task Completion { get; set; } = Task.CompletedTask;

        public int Callers { get; set; }
    }
}
