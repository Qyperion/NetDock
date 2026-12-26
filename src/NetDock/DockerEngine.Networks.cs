using NetDock.Engine;
using NetDock.Networks;

using System.Net;
using System.Net.Http.Json;

namespace NetDock;

public sealed partial class DockerEngine
{
    // A third attempt is needed only if somebody else keeps creating and removing the network between our calls.
    private const int NetworkAttempts = 10;

    // Engines before API 1.44 look for the name without a lock, so requests at the same time create several networks with it.
    private readonly SemaphoreSlim _networkGate = new(1);

    /// <summary>Creates a bridge network, in which containers reach each other by name.</summary>
    /// <remarks>A cancelled call can leave the network behind: the engine may be creating it at that moment.</remarks>
    /// <param name="name">A name that no network of the engine has yet.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The network. Disposing it removes the network.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer. The status is
    /// <see cref="HttpStatusCode.Conflict"/> for a taken name.</exception>
    public async Task<DockerNetwork> CreateNetworkAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var created = await Client.SendAsync(
            new EngineRequest(HttpMethod.Post, "networks/create", $"create network '{name}'")
            {
                Content = JsonContent.Create(new NetworkCreateBody(name), NetworkJsonContext.Default.NetworkCreateBody),
            },
            NetworkJsonContext.Default.NetworkIdentity,
            cancellationToken).ConfigureAwait(false);
        return new DockerNetwork(this, created.Id, name, isCreator: true);
    }

    /// <summary>Finds the network with this name, or creates it as <see cref="CreateNetworkAsync"/> does. Calls at the same
    /// time get the same network.</summary>
    /// <remarks>
    /// <para>On engines before Docker 25 (API version 1.44) that is only so for calls over one connection. Calls at the same time
    /// over several connections can still create several networks with one name.</para>
    /// <para>A cancelled call can leave the network behind: the engine may be creating it at that moment.</para>
    /// </remarks>
    /// <param name="name">The exact name of the network.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The network. Disposing it removes the network only if this call created it.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public async Task<DockerNetwork> GetOrCreateNetworkAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await _networkGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                // Asking for one network by its name would also find one whose id begins with it.
                var networks = await Client.SendAsync(
                    new EngineRequest(HttpMethod.Get, "networks", "list networks"),
                    NetworkJsonContext.Default.NetworkIdentityArray,
                    cancellationToken).ConfigureAwait(false);
                if (networks.FirstOrDefault(n => n.Name == name) is { } existing)
                    return new DockerNetwork(this, existing.Id, name, isCreator: false);

                try
                {
                    return await CreateNetworkAsync(name, cancellationToken).ConfigureAwait(false);
                }
                catch (DockerException exception) when (exception.StatusCode == HttpStatusCode.Conflict && attempt < NetworkAttempts)
                {
                    // Somebody else has created it since the list was made, and may even have removed it again.
                }
            }
        }
        finally
        {
            _networkGate.Release();
        }
    }
}
