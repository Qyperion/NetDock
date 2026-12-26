using NetDock.Cli;
using NetDock.Engine;
using NetDock.Images;

namespace NetDock;

/// <summary>A connection to a Docker engine, which creates containers, networks and volumes, starts Compose projects and builds and
/// pulls images.</summary>
/// <remarks>Safe to use from several threads. Disposing closes the connection and removes nothing: containers, networks, volumes,
/// built images and Compose projects are removed by their own <c>DisposeAsync</c>, so dispose them first.</remarks>
public sealed partial class DockerEngine : IAsyncDisposable
{
    private readonly Func<string, CancellationToken, Task> _pullAsync;

    // Without pullAsync docker pull brings the images, and calls for one image at the same time share it.
    internal DockerEngine(
        EngineClient client,
        DockerCli cli,
        DockerEngineOptions options,
        EngineEndpoint endpoint,
        Func<string, CancellationToken, Task>? pullAsync = null)
    {
        Client = client;
        Cli = cli;
        Options = options;
        Endpoint = endpoint;
        _pullAsync = pullAsync ?? new SharedPulls(PullOnceAsync).PullAsync;
    }

    /// <summary>The host on which the published ports of containers are open, unless <see cref="Containers.PortBinding.HostAddress"/>
    /// names another address: <c>localhost</c> for an engine behind a named pipe or a Unix socket, otherwise the host of its
    /// address, but <c>127.0.0.1</c> for <c>0.0.0.0</c> and <c>[::1]</c> for <c>[::]</c>.</summary>
    /// <remarks>For a container use <see cref="Containers.DockerContainer.GetHostEndpointAsync(int, CancellationToken)"/>: it tells
    /// the right host together with the port. If your code itself runs in a container that has the socket of its host, the ports are
    /// not open on that <c>localhost</c>, and a later version may name another host there.</remarks>
    public string Host => Endpoint.Host;

    internal EngineClient Client { get; }

    internal DockerCli Cli { get; }

    internal DockerEngineOptions Options { get; }

    internal EngineEndpoint Endpoint { get; }

    /// <summary>See <see cref="EngineVersion.IsDockerDesktop"/>.</summary>
    internal bool IsDockerDesktop { get; init; }

    /// <summary>Whether a start clears <see cref="Containers.ContainerInspection.StateSection.OOMKilled"/>, as since Docker Engine
    /// 24.</summary>
    internal bool ClearsOutOfMemory { get; init; } = true;

    /// <summary>Measures how long this machine waits.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>How long it may take to find out why a container has failed. The wait is over by then, so an engine that does not
    /// answer may not hold it much longer. But it does not answer either as long as it starts the container again, and on a slow
    /// machine that takes seconds.</summary>
    internal TimeSpan ReportTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Connects to the engine that the <c>docker</c> command uses, or to
    /// <see cref="DockerEngineOptions.Endpoint"/>, and checks that it answers.</summary>
    /// <param name="options">Null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <exception cref="ArgumentException">An option can never work, for example a relative
    /// <see cref="DockerEngineOptions.Endpoint"/> or a timeout of zero. The message names the option.</exception>
    /// <exception cref="DockerException">Docker does not run, does not answer, is older than Docker Engine 23 or too new for this
    /// library, its address is malformed or not supported, a certificate for TLS is missing, damaged or not accepted, or the
    /// selected Docker context does not exist or cannot be read. The message names the address or the file, and the setting that it
    /// comes from.</exception>
    public static async Task<DockerEngine> ConnectAsync(DockerEngineOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new DockerEngineOptions();
        Validate(options);
        return await ConnectAsync(EngineEndpointResolver.ForThisProcess.Resolve(options), options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Closes the connection, stops the builds, the pulls and the starts of Compose projects that still run and waits until
    /// their <c>docker</c> commands have ended. They and what else still goes on, such as a followed log, a wait or a command in a
    /// container, fail with a <see cref="DockerException"/>, and so does every later call.</summary>
    /// <remarks>What the start of a Compose project has created by then stays, and <see cref="DockerEngineOptions.CleanupFailed"/> says
    /// so.</remarks>
    public ValueTask DisposeAsync()
    {
        Client.Dispose();
        return Cli.DisposeAsync();
    }

    /// <summary>Removes something for its <c>DisposeAsync</c>, which must not throw.</summary>
    internal async ValueTask CleanUpAsync(Func<CancellationToken, Task> removeAsync)
    {
        try
        {
            await removeAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Options.Log?.Invoke(exception.Message);
            Options.CleanupFailed?.Invoke(exception as DockerException ?? new DockerException(exception.Message, exception));
        }
    }

    /// <summary>Waits for removals that run at the same time, for all of them also when one fails.</summary>
    /// <param name="kind">What they remove, for example <c>containers</c>.</param>
    /// <param name="removals">Each removes one thing.</param>
    /// <param name="cancellationToken">The one that they have.</param>
    /// <exception cref="DockerException">Some have failed. The message names every failure.</exception>
    internal static async Task RemoveAllAsync(string kind, IReadOnlyCollection<Task> removals, CancellationToken cancellationToken)
    {
        var all = Task.WhenAll(removals);
        try
        {
            await all.ConfigureAwait(false);
        }
        catch (DockerException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var failures = all.Exception!.InnerExceptions;
            if (failures.Count == 1)
                throw;

            var statuses = failures.OfType<DockerException>().Select(f => f.StatusCode).Distinct().ToArray();
            throw new DockerException(
                string.Join('\n', [$"Docker failed to remove {failures.Count} of {removals.Count} {kind}.", .. failures.Select(f => f.Message)]),
                all.Exception)
            {
                StatusCode = statuses is [var status] ? status : null,
            };
        }
    }

    internal static async Task<DockerEngine> ConnectAsync(EngineEndpoint endpoint, DockerEngineOptions options, CancellationToken cancellationToken)
    {
        var client = new EngineClient(EngineTransport.CreateHandler(endpoint), options, endpoint);
        try
        {
            var engine = await client.NegotiateVersionAsync(cancellationToken).ConfigureAwait(false);
            return new DockerEngine(client, new DockerCli(options, endpoint), options, endpoint)
            {
                IsDockerDesktop = engine.IsDockerDesktop,
                ClearsOutOfMemory = engine.ApiVersion >= new Version(1, 43),
            };
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static void Validate(DockerEngineOptions options)
    {
        if (options.Endpoint is { } endpoint && (!endpoint.IsAbsoluteUri || endpoint is { Scheme: "tcp", Host: "" }))
            throw Invalid(nameof(options.Endpoint), $"has to be a whole address such as tcp://127.0.0.1:2375, and not '{endpoint.OriginalString}'");

        if (options.CertificateDirectory is { } directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw Invalid(nameof(options.CertificateDirectory), "is empty");

            if (options.Endpoint is not { Scheme: "tcp" })
                throw Invalid(
                    nameof(options.CertificateDirectory), $"needs a tcp address in {nameof(DockerEngineOptions)}.{nameof(options.Endpoint)}");
        }

        if (!TimeLimit.IsValid(options.RequestTimeout))
            throw Invalid(nameof(options.RequestTimeout), TimeLimit.Requirement);

        if (!TimeLimit.IsValid(options.ReadinessTimeout))
            throw Invalid(nameof(options.ReadinessTimeout), TimeLimit.Requirement);

        if (!TimeLimit.IsValid(options.HttpAttemptTimeout))
            throw Invalid(nameof(options.HttpAttemptTimeout), TimeLimit.Requirement);

        static ArgumentException Invalid(string option, string problem) => OptionCheck.Invalid<DockerEngineOptions>(option, problem);
    }
}
