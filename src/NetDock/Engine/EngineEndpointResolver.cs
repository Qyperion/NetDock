using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NetDock.Engine;

/// <summary>Finds the engine that the <c>docker</c> command uses, by the same settings in the same order.</summary>
/// <param name="getVariable">Gives the value of an environment variable, or null.</param>
/// <param name="homeDirectory">The directory with <c>.docker</c>, unless a variable names another one.</param>
internal sealed class EngineEndpointResolver(Func<string, string?> getVariable, string homeDirectory)
{
    private const string HostVariable = "DOCKER_HOST";
    private const string ContextVariable = "DOCKER_CONTEXT";
    private const string DefaultContext = "default";
    private const int DefaultPort = 2375;
    private const int DefaultTlsPort = 2376;

    private static readonly Uri DefaultAddress =
        new(OperatingSystem.IsWindows() ? "npipe:////./pipe/docker_engine" : "unix:///var/run/docker.sock");

    // As in the docker command, because with TLS the certificate of the engine has to name it.
    private static readonly string ThisMachine = OperatingSystem.IsWindows() ? "127.0.0.1" : "localhost";

    public static EngineEndpointResolver ForThisProcess => new(Environment.GetEnvironmentVariable, UserProfile);

    private static string UserProfile =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);

    private string ConfigurationDirectory => GetVariable("DOCKER_CONFIG") ?? Path.Combine(HomeDirectory, ".docker");

    // The docker command asks the variable. .NET asks the system on Windows, and elsewhere the variable of this process.
    private string HomeDirectory => GetVariable(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME") ?? homeDirectory;

    /// <param name="environment">The variables of a <c>docker</c> command that has not started yet.</param>
    public static EngineEndpointResolver For(IDictionary<string, string?> environment) =>
        new(name => environment.TryGetValue(name, out var value) ? value : null, UserProfile);

    /// <exception cref="DockerException">A setting is damaged, or TLS is on without the certificate of an authority.</exception>
    public EngineEndpoint Resolve(DockerEngineOptions options)
    {
        if (options.Endpoint is { } endpoint)
            return ResolveOption(endpoint, options.CertificateDirectory);

        // With a blank address the docker command takes the default one, and not that of the current context.
        if (GetVariable(HostVariable) is { } host)
            return string.IsNullOrWhiteSpace(host) ? ResolveDefault() : ResolveHost(host);

        if (GetVariable(ContextVariable) is { } selected)
            return ResolveContext(selected, $"the Docker context '{selected}' in the environment variable DOCKER_CONTEXT");

        if (ReadCurrentContext(options.Log) is { Length: > 0 } current)
            return ResolveContext(current, $"the current Docker context '{current}'");

        return ResolveDefault();
    }

    private static EngineEndpoint ResolveOption(Uri endpoint, string? certificateDirectory)
    {
        const string source = $"{nameof(DockerEngineOptions)}.{nameof(DockerEngineOptions.Endpoint)}";
        if (certificateDirectory is null)
            return CreateEndpoint(endpoint, source, origin: null, tls: null, DefaultPort);

        const string tlsSource = $"{nameof(DockerEngineOptions)}.{nameof(DockerEngineOptions.CertificateDirectory)}";
        return CreateEndpoint(endpoint, source, origin: null, CreateTls(certificateDirectory, isVerified: true, tlsSource), DefaultTlsPort);
    }

    private static Uri ParseAddress(string address, string source)
    {
        // The docker command takes an address without a scheme for TCP, and TCP without a host for this machine.
        const string tcp = "tcp://";
        var full = address.Contains("://", StringComparison.Ordinal) ? address : tcp + address;
        if (full.StartsWith(tcp, StringComparison.Ordinal) && full[tcp.Length..] is "" or [':' or '/', ..])
            full = full.Insert(tcp.Length, ThisMachine);

        return Uri.TryCreate(full, UriKind.Absolute, out var uri)
            ? uri
            : throw new DockerException($"'{address}' from {source} is not the address of a Docker engine.");
    }

    private static EngineEndpoint CreateEndpoint(
        Uri address, string source, IReadOnlyList<(string, string)>? origin, EngineTls? tls, int defaultPort)
    {
        // Like the docker command, speaks no TLS with a pipe or a socket.
        if (address.Scheme != "tcp")
            return new EngineEndpoint(address, source, origin);

        var full = address.Port >= 0 ? address : new Uri($"tcp://{address.Authority}:{defaultPort}{address.AbsolutePath.TrimEnd('/')}");
        return new EngineEndpoint(full, source, origin) { Tls = tls };
    }

    // The docker command refuses a directory without this file. Only a context can do without it.
    private static EngineTls CreateTls(string directory, bool isVerified, string source)
    {
        var tls = new EngineTls(Path.GetFullPath(directory), isVerified);
        return File.Exists(tls.AuthorityFile) ? tls : throw new DockerException($"{source} turns on TLS, but {tls.AuthorityFile} does not exist.");
    }

    private EngineEndpoint ResolveHost(string host)
    {
        const string source = $"the environment variable {HostVariable}";
        var tls = ReadTls();
        // The docker command takes this port also with TLS.
        return CreateEndpoint(ParseAddress(host.Trim(), source), source, [(HostVariable, host), .. tls?.Variables ?? []], tls, DefaultPort);
    }

    private EngineEndpoint ResolveDefault() => ReadTls() is { } tls
        ? new EngineEndpoint(
            new Uri($"tcp://{ThisMachine}:{DefaultTlsPort}"),
            $"the defaults of Docker with {tls.Switch}",
            [(ContextVariable, DefaultContext), .. tls.Variables])
        { Tls = tls }
        : new EngineEndpoint(DefaultAddress, "the defaults of Docker", [(ContextVariable, DefaultContext)]);

    private EngineEndpoint ResolveContext(string name, string source)
    {
        if (name == DefaultContext)
            return ResolveDefault();

        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        var contexts = Path.Combine(ConfigurationDirectory, "contexts");
        var file = Path.Combine(contexts, "meta", id, "meta.json");
        if (!File.Exists(file))
            throw new DockerException($"Cannot find {source}: {file} does not exist.");

        DockerContext.EndpointSection? docker;
        try
        {
            docker = JsonSerializer.Deserialize(File.ReadAllBytes(file), EngineJsonContext.Default.DockerContext)?.Endpoints?.Docker;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new DockerException($"Cannot read {source} from {file}: {exception.Message}", exception);
        }

        (string, string)[] origin = [(ContextVariable, name)];
        if (docker?.Host is not { Length: > 0 } host)
            return new EngineEndpoint(DefaultAddress, source, origin);

        var certificates = Path.GetFullPath(Path.Combine(contexts, "tls", id, "docker"));
        var tls = docker.SkipTLSVerify || Directory.Exists(certificates) ? new EngineTls(certificates, !docker.SkipTLSVerify) : null;
        // For a context the docker command takes the ports of HTTP.
        return CreateEndpoint(ParseAddress(host, source), source, origin, tls, tls is null ? 80 : 443);
    }

    private string? ReadCurrentContext(Action<string>? log)
    {
        var file = Path.Combine(ConfigurationDirectory, "config.json");
        try
        {
            return File.Exists(file)
                ? JsonSerializer.Deserialize(File.ReadAllBytes(file), EngineJsonContext.Default.DockerConfiguration)?.CurrentContext
                : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            // The docker command warns and goes on, too.
            log?.Invoke($"The current Docker context is unknown, because {file} cannot be read: {exception.Message}");
            return null;
        }
    }

    // The docker command does not apply these variables to a context, which has its own setting. Any value turns TLS on, also "0".
    private EngineTls? ReadTls()
    {
        var variable = new[] { "DOCKER_TLS_VERIFY", "DOCKER_TLS" }.FirstOrDefault(v => GetVariable(v) is not null);
        return variable is null
            ? null
            : CreateTls(
                GetVariable("DOCKER_CERT_PATH") ?? ConfigurationDirectory, variable == "DOCKER_TLS_VERIFY", $"The environment variable {variable}");
    }

    private string? GetVariable(string name) => getVariable(name) is { Length: > 0 } value ? value : null;
}
