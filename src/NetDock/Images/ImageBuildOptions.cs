using System.Diagnostics.CodeAnalysis;

namespace NetDock.Images;

/// <summary>What <see cref="DockerEngine.BuildImageAsync"/> builds.</summary>
/// <remarks>Options compare their dictionaries by reference, and a copy made with <c>with</c> gets dictionaries of its own, so it
/// does not equal the original.</remarks>
public sealed record ImageBuildOptions
{
    /// <summary>The name of the image, for example <c>orders-api</c> or <c>orders-api:test</c>; without a tag,
    /// <c>latest</c>.</summary>
    public required string Tag { get; init; }

    /// <summary>The directory whose files the Dockerfile may copy. A relative path starts at the current directory.</summary>
    public required string ContextPath { get; init; }

    /// <summary>The Dockerfile: an absolute path or one that starts at <see cref="ContextPath"/>, unlike in
    /// <c>docker build --file</c>. Null means the file <c>Dockerfile</c> there.</summary>
    public string? Dockerfile { get; init; }

    /// <summary>The stage of the Dockerfile to build. Null builds the last one.</summary>
    public string? Target { get; init; }

    /// <summary>Build arguments, which the Dockerfile declares with <c>ARG</c>.</summary>
    public IDictionary<string, string> Arguments { get; init; } = new Dictionary<string, string>();

    /// <summary>Build arguments whose values stay out of the command line, of exceptions and of
    /// <see cref="DockerEngineOptions.Log"/>.</summary>
    /// <remarks>
    /// <para>An exception has the last lines of the build output. Only a value that is printed there as it was given is
    /// hidden, not a part of it or an encoded form, such as Base64.</para>
    /// <para>To Docker they are ordinary build arguments. <c>docker history</c> shows every one that is declared in the stage that is
    /// built or in a stage from which that one starts with <c>FROM</c>. <c>docker buildx history inspect</c> shows those of every build,
    /// also of a failed one, whichever stage declares them. <see cref="Secrets"/> leave no such trace, but the Dockerfile has to read
    /// them in another way.</para>
    /// <para>The <c>docker</c> command gets each of them as an environment variable of the same name. So a name that the
    /// command itself reads, for example <c>HTTPS_PROXY</c>, also changes what the command does. The names that the library sets
    /// or removes for the command are refused: <c>DOCKER_HOST</c>, <c>DOCKER_CONTEXT</c>, <c>DOCKER_TLS</c>,
    /// <c>DOCKER_TLS_VERIFY</c>, <c>DOCKER_CERT_PATH</c>, <c>DOCKER_BUILDKIT</c> and <c>BUILDX_BUILDER</c>. Windows does not tell
    /// names apart that differ only in case, so there two such names are refused, too.</para>
    /// </remarks>
    public IDictionary<string, string> SecretArguments { get; init; } = new Dictionary<string, string>();

    /// <summary>Secrets of BuildKit. The instruction <c>RUN --mount=type=secret,id=feed-token</c> of the Dockerfile finds the one
    /// with the key <c>feed-token</c> in the file <c>/run/secrets/feed-token</c>, and no other instruction sees it.</summary>
    /// <remarks>Neither the image nor the records of Docker keep the values. In the output of a build they are hidden like those of
    /// <see cref="SecretArguments"/>.</remarks>
    public IDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>();

    // For "with". The generated constructor would share the dictionaries, so a change of the copy would change the original.
    [SetsRequiredMembers]
    private ImageBuildOptions(ImageBuildOptions original)
    {
        Tag = original.Tag;
        ContextPath = original.ContextPath;
        Dockerfile = original.Dockerfile;
        Target = original.Target;
        Arguments = new Dictionary<string, string>(original.Arguments);
        SecretArguments = new Dictionary<string, string>(original.SecretArguments);
        Secrets = new Dictionary<string, string>(original.Secrets);
    }
}
