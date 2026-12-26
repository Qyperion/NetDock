using NetDock.Engine;

using System.Net;

namespace NetDock.Volumes;

/// <summary>A named volume of the engine. Disposing it removes the volume if this object created it.</summary>
/// <remarks>Safe to use from several threads.</remarks>
public sealed class DockerVolume : IAsyncDisposable
{
    private readonly DockerEngine _engine;
    private volatile bool _isGone;

    internal DockerVolume(DockerEngine engine, VolumeDescription description, bool isCreator)
    {
        _engine = engine;
        Description = description;
        IsCreator = isCreator;
    }

    /// <summary>The name, for <see cref="Containers.VolumeMount.VolumeName"/>.</summary>
    public string Name => Description.Name;

    internal VolumeDescription Description { get; }

    internal bool IsCreator { get; }

    private string Removal => $"remove volume '{Name}'";

    /// <summary>Removes the volume with all its files, whoever created it. A volume that is already gone is no error.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="DockerException">The engine refused or did not answer. The status is
    /// <see cref="HttpStatusCode.Conflict"/> while a container uses the volume, running or not.</exception>
    public async Task RemoveAsync(CancellationToken cancellationToken = default)
    {
        await _engine.Client.SendAsync(CreateRequest(HttpMethod.Delete, Removal), cancellationToken).ConfigureAwait(false);
        _isGone = true;
    }

    /// <summary>Removes the volume if this object created it; one that existed before stays.</summary>
    /// <remarks>Never throws: a failure, for example because a container still uses the volume, goes to
    /// <see cref="DockerEngineOptions.CleanupFailed"/>.</remarks>
    public ValueTask DisposeAsync() => IsCreator && !_isGone ? _engine.CleanUpAsync(RemoveOwnAsync) : ValueTask.CompletedTask;

    /// <summary>Whether another volume has the name by now.</summary>
    /// <param name="operation">What fails if the engine does not tell, for example <c>remove container 'redis'</c>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    internal async Task<bool> IsReplacedAsync(string operation, CancellationToken cancellationToken)
    {
        var volume = await FindAsync(operation, cancellationToken).ConfigureAwait(false);
        return volume.Name == Name && volume != Description;
    }

    /// <summary>Removes the volume that this object stands for. A volume has no id. If somebody has removed this one, nobody has the name
    /// now, or another volume with other files.</summary>
    internal async Task RemoveOwnAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (await FindAsync(Removal, cancellationToken).ConfigureAwait(false) == Description)
                await RemoveAsync(cancellationToken).ConfigureAwait(false);

            _isGone = true;
        }
        catch (DockerException) when (_isGone)
        {
            // Another call on this object has removed it, and then the connection was disposed.
        }
    }

    // Without a name if there is none.
    private Task<VolumeDescription> FindAsync(string operation, CancellationToken cancellationToken) => _engine.Client.SendAsync(
        CreateRequest(HttpMethod.Get, operation), VolumeJsonContext.Default.VolumeDescription, cancellationToken);

    private EngineRequest CreateRequest(HttpMethod method, string operation) =>
        new(method, $"volumes/{Uri.EscapeDataString(Name)}", operation) { AlsoAccepted = [HttpStatusCode.NotFound] };
}
