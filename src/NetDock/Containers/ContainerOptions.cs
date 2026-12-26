using NetDock.Images;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;

namespace NetDock.Containers;

/// <summary>What <see cref="DockerEngine.CreateContainerAsync"/> and <see cref="DockerEngine.GetOrCreateContainerAsync"/> create. Only
/// <see cref="Image"/> is required, and for the second one also <see cref="Name"/>.</summary>
/// <remarks>
/// <para>All values reach Docker exactly as given: quotes, spaces, backslashes, <c>$</c> and line breaks need no escaping.</para>
/// <para>Options compare their collections by reference, and a copy made with <c>with</c> gets dictionaries of its own, so it does
/// not equal the original.</para>
/// </remarks>
public sealed record ContainerOptions
{
    /// <summary>The image: a name, for example <c>redis:alpine</c>, which without a tag means <c>latest</c>, or an id, as the one of
    /// an image that <see cref="DockerEngine.BuildImageAsync"/> has built.</summary>
    public required string Image { get; init; }

    /// <summary>The name of the container, under which others in <see cref="Network"/> reach it. Null lets Docker choose
    /// one.</summary>
    public string? Name { get; init; }

    /// <summary>Whether a container that already has this <see cref="Name"/>, running or not, is removed first, together with
    /// its anonymous volumes. Otherwise a taken name is an error. Needs a <see cref="Name"/>.</summary>
    /// <remarks><see cref="DockerEngine.GetOrCreateContainerAsync"/> keeps the container that these options describe. It removes one with
    /// other settings or another image, one whose network is gone, and one that it has not created.</remarks>
    public bool ReplaceExisting { get; init; }

    /// <summary>When the image is pulled; by default only when the engine does not have it.</summary>
    public PullPolicy PullPolicy { get; init; }

    /// <summary>Environment variables, added to those of the image.</summary>
    public IDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Replaces the entrypoint of the image and drops its default command. Empty keeps both.</summary>
    public IReadOnlyList<string> Entrypoint { get; init; } = [];

    /// <summary>The arguments of the entrypoint, in place of the default command of the image. Empty keeps it.</summary>
    public IReadOnlyList<string> Command { get; init; } = [];

    /// <summary>The TCP and UDP ports that are open on the host while the container runs, by default also for other machines: see
    /// <see cref="PortBinding.HostAddress"/>.</summary>
    public IReadOnlyList<PortBinding> Ports { get; init; } = [];

    /// <summary>The name of the network to join. Null joins the default network of Docker, in which containers do not find
    /// each other by name. An empty name is refused. A network that does not exist fails the start, not the creation.</summary>
    public string? Network { get; init; }

    /// <summary>Further names of the container in <see cref="Network"/>.</summary>
    public IReadOnlyList<string> NetworkAliases { get; init; } = [];

    /// <summary>Directories kept in memory: the path in the container and its mount options, for example
    /// <c>uid=10001,mode=0700,size=64m</c>, or an empty string for the defaults. A stop empties them.</summary>
    public IDictionary<string, string> Tmpfs { get; init; } = new Dictionary<string, string>();

    /// <summary>Files and directories of the host that the container sees.</summary>
    public IReadOnlyList<BindMount> BindMounts { get; init; } = [];

    /// <summary>Named volumes that the container sees. They keep their files when the container is removed.</summary>
    public IReadOnlyList<VolumeMount> Volumes { get; init; } = [];

    /// <summary>Resource limits of the processes in the container.</summary>
    public IReadOnlyList<Ulimit> Ulimits { get; init; } = [];

    /// <summary>Labels, by which <see cref="ContainerFilter"/> finds the container again.</summary>
    public IDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();

    /// <summary>The user that runs the process: a name or id, with a group after a colon if needed. Null keeps the user of
    /// the image.</summary>
    public string? User { get; init; }

    /// <summary>The directory in which the process starts. Null keeps that of the image.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Changes the body of the Engine API request just before it is sent, after all other options are in it. For
    /// fields without an option here, for example
    /// <c>request => request["HostConfig"]!["Privileged"] = true</c>.</summary>
    /// <remarks>The platform, for example <c>linux/arm64</c>, is a parameter of the request and not in its body. The environment
    /// variable <c>DOCKER_DEFAULT_PLATFORM</c> decides for which one an image is pulled or built.</remarks>
    public Action<JsonObject>? ConfigureRequest { get; init; }

    // For "with". The generated constructor would share the dictionaries, so a change of the copy would change the original.
    [SetsRequiredMembers]
    private ContainerOptions(ContainerOptions original)
    {
        Image = original.Image;
        Name = original.Name;
        ReplaceExisting = original.ReplaceExisting;
        PullPolicy = original.PullPolicy;
        Environment = new Dictionary<string, string>(original.Environment);
        Entrypoint = original.Entrypoint;
        Command = original.Command;
        Ports = original.Ports;
        Network = original.Network;
        NetworkAliases = original.NetworkAliases;
        Tmpfs = new Dictionary<string, string>(original.Tmpfs);
        BindMounts = original.BindMounts;
        Volumes = original.Volumes;
        Ulimits = original.Ulimits;
        Labels = new Dictionary<string, string>(original.Labels);
        User = original.User;
        WorkingDirectory = original.WorkingDirectory;
        ConfigureRequest = original.ConfigureRequest;
    }
}
