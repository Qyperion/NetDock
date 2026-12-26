namespace NetDock;

/// <summary>Settings of a connection to a Docker engine. The defaults suit a local Docker.</summary>
public sealed record DockerEngineOptions
{
    /// <summary>The address of the engine, for example <c>npipe:////./pipe/docker_engine</c>,
    /// <c>unix:///var/run/docker.sock</c> or <c>tcp://127.0.0.1:2375</c>. SSH is not supported.</summary>
    /// <remarks>Null finds the engine that the <c>docker</c> command uses: the address in <c>DOCKER_HOST</c>, the context in
    /// <c>DOCKER_CONTEXT</c>, the current context of the Docker configuration, then the default address of the
    /// system. TLS is used if one of these settings asks for it, with the certificates that the command uses.</remarks>
    public Uri? Endpoint { get; init; }

    /// <summary>Turns on TLS for a <c>tcp</c> address in <see cref="Endpoint"/>: the directory with <c>ca.pem</c>,
    /// <c>cert.pem</c> and <c>key.pem</c>, as in <c>DOCKER_CERT_PATH</c>. A relative path starts at the current
    /// directory.</summary>
    /// <remarks>The certificate of the engine has to come from a root authority in <c>ca.pem</c> and to name the host of
    /// <see cref="Endpoint"/>. <c>cert.pem</c> and <c>key.pem</c> are only needed for an engine that wants a certificate from its
    /// clients, as with <c>dockerd --tlsverify</c>.</remarks>
    public string? CertificateDirectory { get; init; }

    /// <summary>How long the engine may take to answer one request; two minutes by default.
    /// <see cref="Timeout.InfiniteTimeSpan"/> stands for no limit.</summary>
    /// <remarks>It does not limit builds, pulls, starts of Compose projects, commands in a container, copying files, reading a log and
    /// the <c>Wait…</c> methods: they take as long as they need or as their own timeout allows. The timeout of
    /// <see cref="Containers.DockerContainer.StopAsync"/> is added to it.</remarks>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How long the <c>Wait…</c> methods of <see cref="Containers.DockerContainer"/> wait when the call gives no
    /// timeout; one minute by default. <see cref="Timeout.InfiniteTimeSpan"/> stands for no limit.</summary>
    public TimeSpan ReadinessTimeout { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>How long a container may take to answer one attempt of
    /// <see cref="Containers.DockerContainer.WaitForHttpAsync"/>; five seconds by default. <see cref="Timeout.InfiniteTimeSpan"/>
    /// stands for no limit.</summary>
    /// <remarks>After that the next attempt follows, so an address that always answers later is never ready.</remarks>
    public TimeSpan HttpAttemptTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Receives a line for each request to the engine and each <c>docker</c> command, the warnings of the engine
    /// about a new container and those of Docker Compose, a warning when the Docker configuration cannot be read or the temporary
    /// directory of a build cannot be deleted, why <see cref="DockerEngine.GetOrCreateContainerAsync"/> replaces a container, what
    /// <see cref="Containers.DockerContainer.CopyFromAsync"/> leaves out, and the failures that go to
    /// <see cref="CleanupFailed"/>.</summary>
    /// <remarks>Called from several threads, also at the same time, and must not throw. Request bodies and the values of
    /// <see cref="Images.ImageBuildOptions.SecretArguments"/>, <see cref="Images.ImageBuildOptions.Secrets"/> and
    /// <see cref="Compose.ComposeOptions.SecretEnvironment"/> never appear in it.</remarks>
    public Action<string>? Log { get; init; }

    /// <summary>Receives the failure when the <c>DisposeAsync</c> of a container, a network, a volume, an image or a Compose project
    /// cannot remove it, because <c>DisposeAsync</c> does not throw. It probably still exists, or a part of it.</summary>
    /// <remarks>It is the same when a failed or cancelled start of a Compose project cannot remove what it has created. Without this
    /// and without <see cref="Log"/> nobody learns of such a failure, except from a <see cref="Testing.DockerFixture"/>, which throws
    /// it at its end. Called from several threads, also at the same time, and must not throw.</remarks>
    public Action<DockerException>? CleanupFailed { get; init; }
}
