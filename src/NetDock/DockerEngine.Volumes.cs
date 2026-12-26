using NetDock.Engine;
using NetDock.Volumes;

using System.Net;
using System.Net.Http.Json;

namespace NetDock;

public sealed partial class DockerEngine
{
    /// <summary>Creates a volume, which keeps files apart from the containers that use them.</summary>
    /// <remarks>A cancelled call can leave the volume behind: the engine may be creating it at that moment.</remarks>
    /// <param name="name">A name that no volume of the engine has yet.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The volume. Disposing it removes the volume.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer. The status is
    /// <see cref="HttpStatusCode.Conflict"/> for a taken name.</exception>
    public async Task<DockerVolume> CreateVolumeAsync(string name, CancellationToken cancellationToken = default)
    {
        var volume = await GetOrCreateVolumeAsync(name, cancellationToken).ConfigureAwait(false);
        // The engine takes this for a success. Conflict is its status for a taken name of a container or a network.
        return volume.IsCreator
            ? volume
            : throw DockerException.FailedTo(
                $"create volume '{name}'", "a volume with this name already exists.", status: HttpStatusCode.Conflict);
    }

    /// <summary>Finds the volume with this name, or creates it as <see cref="CreateVolumeAsync"/> does. Calls at the same time
    /// get the same volume.</summary>
    /// <remarks>A cancelled call can leave the volume behind: the engine may be creating it at that moment.</remarks>
    /// <param name="name">The name of the volume.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The volume, with the files that it already has. Disposing it removes the volume only if this call created
    /// it.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    /// <exception cref="DockerException">The engine refused or did not answer.</exception>
    public async Task<DockerVolume> GetOrCreateVolumeAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return await GetOrCreateVolumeAsync(name, composeProject: null, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="name">The name of the volume.</param>
    /// <param name="composeProject">See <see cref="VolumeDescription.LabelsSection.ComposeProject"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    internal async Task<DockerVolume> GetOrCreateVolumeAsync(string name, string? composeProject, CancellationToken cancellationToken)
    {
        var wanted = new VolumeDescription(name, new(Creation: Guid.NewGuid().ToString("N"), composeProject));
        var found = await Client.SendAsync(
            new EngineRequest(HttpMethod.Post, "volumes/create", $"create volume '{name}'")
            {
                Content = JsonContent.Create(wanted, VolumeJsonContext.Default.VolumeDescription),
            },
            VolumeJsonContext.Default.VolumeDescription,
            cancellationToken).ConfigureAwait(false);

        // The engine answers with the volume that has the name, new or not. Only a new one has the label of this request.
        return new DockerVolume(this, wanted, isCreator: found == wanted);
    }
}
