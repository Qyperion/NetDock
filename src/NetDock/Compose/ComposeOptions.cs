using System.Diagnostics.CodeAnalysis;

namespace NetDock.Compose;

/// <summary>What <see cref="DockerEngine.StartComposeProjectAsync"/> starts. Only <see cref="Files"/> is required.</summary>
/// <remarks>Options compare their collections by reference, and a copy made with <c>with</c> gets dictionaries of its own, so it does
/// not equal the original.</remarks>
public sealed record ComposeOptions
{
    /// <summary>The Compose files, for example <c>compose.yaml</c>. A relative path starts at the current directory. A later file adds
    /// to the earlier ones and overrides them, as with <c>docker compose --file</c>.</summary>
    /// <remarks>Relative paths in all of the files start at the directory of the first one. A file <c>.env</c> there counts, too.</remarks>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>The name of the project: lowercase Latin letters, digits, <c>-</c> and <c>_</c>. Null gives every call a new name, so
    /// one set of files can run several times at the same time.</summary>
    /// <remarks>Docker begins the names of the containers, networks and volumes with it. A <c>name</c> in the files does not
    /// count. Choose a name that nobody else uses: a project that somebody starts with the <c>docker</c> command is not noticed while it
    /// still pulls or builds images.</remarks>
    public string? ProjectName { get; init; }

    /// <summary>Whether a project that already has this <see cref="ProjectName"/>, running or not, is removed first, together with its
    /// volumes and their data. Otherwise a taken name is an error. Needs a <see cref="ProjectName"/>.</summary>
    /// <remarks>The removal begins when nothing of that project has been created for two seconds, because another run may still be
    /// starting it.</remarks>
    public bool ReplaceExisting { get; init; }

    /// <summary>The services to start, and with them those that they depend on. Empty starts all, but a service with a profile only if
    /// the variable <c>COMPOSE_PROFILES</c> names the profile.</summary>
    public IReadOnlyList<string> Services { get; init; } = [];

    /// <summary>Environment variables for the <c>docker compose</c> command, which puts their values in place of <c>${NAME}</c> in the
    /// files. They come before those of this process and of a file <c>.env</c>.</summary>
    /// <remarks>
    /// <para>A secret belongs in <see cref="SecretEnvironment"/>: the exception of a failed start has the last lines of the command and
    /// of the containers, and they can have such a value in them.</para>
    /// <para>The names that the library itself sets or removes for the command are refused: <c>DOCKER_HOST</c>, <c>DOCKER_CONTEXT</c>,
    /// <c>DOCKER_TLS</c>, <c>DOCKER_TLS_VERIFY</c>, <c>DOCKER_CERT_PATH</c>, <c>DOCKER_BUILDKIT</c> and <c>BUILDX_BUILDER</c>. So are
    /// <c>COMPOSE_FILE</c> and <c>COMPOSE_PROJECT_NAME</c>, for which there are <see cref="Files"/> and
    /// <see cref="ProjectName"/>.</para>
    /// </remarks>
    public IDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Further variables like those in <see cref="Environment"/>, whose values stay out of the exceptions of the start and of
    /// <see cref="DockerEngineOptions.Log"/>: <c>***</c> stands for each of them.</summary>
    /// <remarks>Later the log of a container, also in the exception of a wait, shows what the container has written.</remarks>
    public IDictionary<string, string> SecretEnvironment { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether images are built even if they exist. By default Compose builds only what the engine does not have.</summary>
    /// <remarks>An image without a name in the files is always built, because it is removed with its project. One with a name
    /// (<c>image</c> beside <c>build</c>) stays, and without this option the next start takes it as it is.</remarks>
    public bool Build { get; init; }

    // For "with". The generated constructor would share the dictionaries, so a change of the copy would change the original.
    [SetsRequiredMembers]
    private ComposeOptions(ComposeOptions original)
    {
        Files = original.Files;
        ProjectName = original.ProjectName;
        ReplaceExisting = original.ReplaceExisting;
        Services = original.Services;
        Environment = new Dictionary<string, string>(original.Environment);
        SecretEnvironment = new Dictionary<string, string>(original.SecretEnvironment);
        Build = original.Build;
    }
}
