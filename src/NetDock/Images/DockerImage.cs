using NetDock.Engine;

using System.Net;

namespace NetDock.Images;

/// <summary>An image that <see cref="DockerEngine.BuildImageAsync"/> has built. Disposing it removes the image.</summary>
/// <remarks>Dispose the containers of the image first. An image that nobody disposes stays in the engine. The next build is nearly as
/// fast without it, because Docker keeps the layers in its build cache. Safe to use from several threads.</remarks>
public sealed class DockerImage : IAsyncDisposable
{
    private readonly DockerEngine _engine;
    private readonly string _tag;
    private volatile bool _isGone;

    internal DockerImage(DockerEngine engine, string id, string tag)
    {
        _engine = engine;
        _tag = tag;
        Id = id;
    }

    /// <summary>The id, for <see cref="Containers.ContainerOptions.Image"/>. A container that has it is of exactly this build, while
    /// <see cref="ImageBuildOptions.Tag"/> may lead to a later one of somebody else.</summary>
    public string Id { get; }

    /// <summary>Takes <see cref="ImageBuildOptions.Tag"/> from the image and removes the image, if it has no other name. If a build of
    /// other files has the tag by now, its image stays. An image that is already gone is no error.</summary>
    /// <remarks>Two builds of the same files can be one image, for example without the containerd image store. If they also have the
    /// same tag, this removes it for both.</remarks>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <exception cref="DockerException">The engine refused or did not answer. The status is <see cref="HttpStatusCode.Conflict"/> while a
    /// container uses the image, running or not.</exception>
    public async Task RemoveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Not simply by the id: without the containerd image store, builds of the same files share one, under all their tags.
            if ((await FindAsync(_tag, cancellationToken).ConfigureAwait(false)).Id == Id)
                await RemoveAsync(_tag, cancellationToken).ConfigureAwait(false);
            else if ((await FindAsync(Id, cancellationToken).ConfigureAwait(false)).RepoTags is null or [])
                await RemoveAsync(Id, cancellationToken).ConfigureAwait(false);

            _isGone = true;
        }
        catch (DockerException) when (_isGone)
        {
            // Another call on this object has removed it, and then the connection was disposed.
        }
    }

    /// <summary>Removes the image as <see cref="RemoveAsync(CancellationToken)"/> does.</summary>
    /// <remarks>Never throws: a failure, for example because a container still uses the image, goes to
    /// <see cref="DockerEngineOptions.CleanupFailed"/>.</remarks>
    public ValueTask DisposeAsync() => _isGone ? ValueTask.CompletedTask : _engine.CleanUpAsync(RemoveAsync);

    private Task<ImageDescription> FindAsync(string image, CancellationToken cancellationToken) => _engine.Client.SendAsync(
        CreateRequest(HttpMethod.Get, $"images/{image}/json"), ImageJsonContext.Default.ImageDescription, cancellationToken);

    private Task RemoveAsync(string image, CancellationToken cancellationToken) =>
        _engine.Client.SendAsync(CreateRequest(HttpMethod.Delete, $"images/{image}"), cancellationToken);

    private EngineRequest CreateRequest(HttpMethod method, string path) =>
        new(method, path, $"remove image '{_tag}'") { AlsoAccepted = [HttpStatusCode.NotFound] };
}
