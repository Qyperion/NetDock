namespace NetDock.Tests.Fakes;

/// <summary>Records the images instead of pulling them.</summary>
/// <param name="pull">Runs during every pull, for example to fail it.</param>
internal sealed class FakeImagePuller(Action? pull = null)
{
    public List<string> Images { get; } = [];

    public Task PullAsync(string image, CancellationToken cancellationToken)
    {
        Images.Add(image);
        pull?.Invoke();
        return Task.CompletedTask;
    }
}
