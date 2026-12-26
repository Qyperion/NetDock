using NetDock.Engine;

using System.Net;

namespace NetDock.Networks;

/// <summary>A network of the engine. Disposing it removes the network if this object created it.</summary>
/// <remarks>Safe to use from several threads.</remarks>
public sealed class DockerNetwork : IAsyncDisposable
{
    private readonly DockerEngine _engine;
    private readonly bool _isCreator;
    private volatile bool _isGone;

    internal DockerNetwork(DockerEngine engine, string id, string name, bool isCreator)
    {
        _engine = engine;
        _isCreator = isCreator;
        Id = id;
        Name = name;
    }

    /// <summary>The full id.</summary>
    public string Id { get; }

    /// <summary>The name, for <see cref="Containers.ContainerOptions.Network"/>.</summary>
    public string Name { get; }

    /// <summary>Removes the network, whoever created it. A network that is already gone is no error.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="DockerException">The engine refused or did not answer. The status is
    /// <see cref="HttpStatusCode.Forbidden"/> while running containers use the network.</exception>
    public async Task RemoveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _engine.Client.SendAsync(
                new EngineRequest(HttpMethod.Delete, $"networks/{Id}", $"remove network '{Name}'") { AlsoAccepted = [HttpStatusCode.NotFound] },
                cancellationToken).ConfigureAwait(false);
            _isGone = true;
        }
        catch (DockerException) when (_isGone)
        {
            // Another call on this object has removed it, and then the connection was disposed.
        }
    }

    /// <summary>Removes the network if this object created it; one that existed before stays.</summary>
    /// <remarks>Never throws: a failure, for example because running containers still use the network, goes to
    /// <see cref="DockerEngineOptions.CleanupFailed"/>.</remarks>
    public ValueTask DisposeAsync() => _isCreator && !_isGone ? _engine.CleanUpAsync(RemoveAsync) : ValueTask.CompletedTask;
}
