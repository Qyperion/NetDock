using NetDock.Engine;

using System.Security.AccessControl;
using System.Security.Principal;

namespace NetDock.Tests.Engine;

public sealed class EngineEndpointResolverTests : IDisposable
{
    // The docker command keeps a context in a directory whose name is the SHA-256 hash of the context name.
    private const string DesktopLinuxId = "fe9c6bd7a66301f49ca9b6a70b217107cd1284598bfc254700c989b916da791e";
    private const string RemoteId = "b71199ebd070b36beab7317920c2c2f1d777df8d05e5527d8458fda57cb17a7a";

    private readonly string _home = Directory.CreateTempSubdirectory("docker-home-").FullName;
    private readonly Dictionary<string, string> _variables = [];
    private readonly List<string> _log = [];

    private static string DefaultAddress => OperatingSystem.IsWindows() ? "npipe:////./pipe/docker_engine" : "unix:///var/run/docker.sock";

    private static string ThisMachine => OperatingSystem.IsWindows() ? "127.0.0.1" : "localhost";

    private string Certificates => Path.Combine(_home, "certificates");

    [Fact]
    public void Resolve_SeveralSettings_AreTakenInTheOrderOfTheDockerCommand()
    {
        // Arrange
        WriteContext(DesktopLinuxId, "tcp://current:1");
        WriteContext(RemoteId, "tcp://selected:2");

        // Act
        var nothing = Resolve();
        WriteConfiguration("""{"auths":{},"currentContext":"desktop-linux"}""");
        var currentContext = Resolve();
        _variables["DOCKER_CONTEXT"] = "remote";
        var contextVariable = Resolve();
        _variables["DOCKER_HOST"] = "tcp://host:3";
        var hostVariable = Resolve();
        var option = Resolve("tcp://option:4");

        // Assert
        Assert.Equal($"The address {DefaultAddress} comes from the defaults of Docker.", nothing.ToString());
        Assert.Equal("The address tcp://current:1 comes from the current Docker context 'desktop-linux'.", currentContext.ToString());
        Assert.Equal(
            "The address tcp://selected:2 comes from the Docker context 'remote' in the environment variable DOCKER_CONTEXT.",
            contextVariable.ToString());
        Assert.Equal("The address tcp://host:3 comes from the environment variable DOCKER_HOST.", hostVariable.ToString());
        Assert.Equal("The address tcp://option:4 comes from DockerEngineOptions.Endpoint.", option.ToString());
        Assert.Equal([("DOCKER_CONTEXT", "default")], nothing.Origin!);
        Assert.Equal([("DOCKER_CONTEXT", "desktop-linux")], currentContext.Origin!);
        Assert.Equal([("DOCKER_CONTEXT", "remote")], contextVariable.Origin!);
        Assert.Equal([("DOCKER_HOST", "tcp://host:3")], hostVariable.Origin!);
        Assert.Null(option.Origin);
        Assert.All([nothing, currentContext, contextVariable, hostVariable, option], e => Assert.Null(e.Tls));
        Assert.Empty(_log);
    }

    [Fact]
    public void Resolve_EmptyVariables_CountAsAbsent()
    {
        // Arrange
        WriteContext(DesktopLinuxId, "tcp://current:1");
        WriteConfiguration("""{"currentContext":"desktop-linux"}""");
        string[] names =
            ["DOCKER_HOST", "DOCKER_CONTEXT", "DOCKER_CONFIG", "DOCKER_TLS_VERIFY", "DOCKER_TLS", "DOCKER_CERT_PATH", "USERPROFILE", "HOME"];
        foreach (var name in names)
            _variables[name] = "";

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal("tcp://current:1", endpoint.Address.OriginalString);
    }

    [Fact]
    public void Resolve_ConfigurationDirectoryVariable_ReplacesTheOneInTheHome()
    {
        // Arrange
        WriteConfiguration("""{"currentContext":"remote"}""");
        WriteConfiguration("""{"currentContext":"desktop-linux"}""", "other");
        WriteContext(DesktopLinuxId, "tcp://other:1", "other");
        _variables["DOCKER_CONFIG"] = Path.Combine(_home, "other");

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal("tcp://other:1", endpoint.Address.OriginalString);
    }

    [Theory]
    [InlineData("USERPROFILE", true)]
    [InlineData("HOME", false)]
    public void Resolve_VariableOfTheHome_CountsOnlyOnItsSystem(string variable, bool isOfWindows)
    {
        // Arrange
        WriteConfiguration("""{"currentContext":"remote"}""", "profile/.docker");
        WriteContext(RemoteId, "tcp://profile:1", "profile/.docker");
        _variables[variable] = Path.Combine(_home, "profile");

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(OperatingSystem.IsWindows() == isOfWindows ? "tcp://profile:1" : DefaultAddress, endpoint.Address.OriginalString);
    }

    [Theory]
    [InlineData("""{"currentContext":"default"}""", null)]
    [InlineData("""{"currentContext":"desktop-linux"}""", "default")]
    [InlineData("""{"currentContext":""}""", null)]
    [InlineData("""{"auths":{}}""", null)]
    public void Resolve_DefaultContext_IsTheDefaultAddress(string configuration, string? variable)
    {
        // Arrange
        WriteConfiguration(configuration);
        if (variable is not null)
            _variables["DOCKER_CONTEXT"] = variable;

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal($"The address {DefaultAddress} comes from the defaults of Docker.", endpoint.ToString());
    }

    [Fact]
    public void Resolve_ContextWithoutAddress_IsTheDefaultAddress()
    {
        // Arrange
        Write(
            """{"Name":"remote","Metadata":{},"Endpoints":{"docker":{"SkipTLSVerify":false}}}""",
            ".docker", "contexts", "meta", RemoteId, "meta.json");
        _variables["DOCKER_CONTEXT"] = "remote";

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(DefaultAddress, endpoint.Address.OriginalString);
        Assert.Equal([("DOCKER_CONTEXT", "remote")], endpoint.Origin!);
    }

    [Theory]
    [InlineData("""{ "currentContext": """)]
    [InlineData("""{ "currentContext": 5 }""")]
    [InlineData("")]
    public void Resolve_DamagedConfiguration_IsLoggedAndTheDefaultAddressTaken(string configuration)
    {
        // Arrange
        WriteConfiguration(configuration);

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(DefaultAddress, endpoint.Address.OriginalString);
        Assert.StartsWith(
            $"The current Docker context is unknown, because {Path.Combine(_home, ".docker", "config.json")} cannot be read: ",
            Assert.Single(_log),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"currentContext":"remote"}""", null, "the current Docker context 'remote'")]
    [InlineData("{}", "remote", "the Docker context 'remote' in the environment variable DOCKER_CONTEXT")]
    public void Resolve_MissingContext_ThrowsWithItsNameAndItsSource(string configuration, string? variable, string source)
    {
        // Arrange
        WriteConfiguration(configuration);
        if (variable is not null)
            _variables["DOCKER_CONTEXT"] = variable;

        // Act
        var exception = Assert.Throws<DockerException>(() => Resolve());

        // Assert
        Assert.Equal(
            $"Cannot find {source}: {Path.Combine(_home, ".docker", "contexts", "meta", RemoteId, "meta.json")} does not exist.", exception.Message);
    }

    [Fact]
    public void Resolve_DamagedContext_ThrowsWithItsNameAndItsFile()
    {
        // Arrange
        Write("""{ "Name": """, ".docker", "contexts", "meta", RemoteId, "meta.json");
        _variables["DOCKER_CONTEXT"] = "remote";

        // Act
        var exception = Assert.Throws<DockerException>(() => Resolve());

        // Assert
        Assert.StartsWith(
            "Cannot read the Docker context 'remote' in the environment variable DOCKER_CONTEXT "
            + $"from {Path.Combine(_home, ".docker", "contexts", "meta", RemoteId, "meta.json")}: ",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Resolve_ConfigurationThatCannotBeRead_IsLoggedAndTheDefaultAddressTaken(bool isInUse)
    {
        // Arrange
        WriteConfiguration("""{"currentContext":"remote"}""");
        using var _ = Close(isInUse, ".docker", "config.json");

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(DefaultAddress, endpoint.Address.OriginalString);
        Assert.StartsWith("The current Docker context is unknown, because ", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Resolve_ContextThatCannotBeRead_ThrowsWithItsName(bool isInUse)
    {
        // Arrange
        WriteContext(RemoteId, "tcp://selected:2");
        _variables["DOCKER_CONTEXT"] = "remote";
        using var _ = Close(isInUse, ".docker", "contexts", "meta", RemoteId, "meta.json");

        // Act
        var exception = Assert.Throws<DockerException>(() => Resolve());

        // Assert
        Assert.StartsWith(
            "Cannot read the Docker context 'remote' in the environment variable DOCKER_CONTEXT from ", exception.Message, StringComparison.Ordinal);
    }

    // The command does not read the value, so "0" turns TLS on, too.
    [Theory]
    [InlineData("1", null, true)]
    [InlineData("0", null, true)]
    [InlineData(null, "1", false)]
    [InlineData("1", "1", true)]
    public void Resolve_TlsVariables_TurnItOnWithTheCertificatesOfTheirDirectory(string? verify, string? tls, bool isVerified)
    {
        // Arrange
        Write("authority", "certificates", "ca.pem");
        _variables["DOCKER_HOST"] = "tcp://build-server:2376";
        _variables["DOCKER_TLS_VERIFY"] = verify ?? "";
        _variables["DOCKER_TLS"] = tls ?? "";
        _variables["DOCKER_CERT_PATH"] = Certificates;

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(new EngineTls(Certificates, isVerified), endpoint.Tls);
        Assert.Equal(
            [("DOCKER_HOST", "tcp://build-server:2376"), (isVerified ? "DOCKER_TLS_VERIFY" : "DOCKER_TLS", "1"), ("DOCKER_CERT_PATH", Certificates)],
            endpoint.Origin!);
    }

    [Fact]
    public void Resolve_TlsVariableWithoutAHost_IsAPortOfThisMachine()
    {
        // Arrange
        Write("authority", "certificates", "ca.pem");
        _variables["DOCKER_TLS_VERIFY"] = "1";
        _variables["DOCKER_CERT_PATH"] = Certificates;

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal($"The address tcp://{ThisMachine}:2376 comes from the defaults of Docker with DOCKER_TLS_VERIFY.", endpoint.ToString());
        Assert.Equal([("DOCKER_CONTEXT", "default"), ("DOCKER_TLS_VERIFY", "1"), ("DOCKER_CERT_PATH", Certificates)], endpoint.Origin!);
    }

    [Theory]
    [InlineData(".docker", null)]
    [InlineData("other", "other")]
    public void Resolve_NoDirectoryForTheCertificates_TakesThatOfTheConfiguration(string directory, string? configuration)
    {
        // Arrange
        Write("authority", directory, "ca.pem");
        _variables["DOCKER_TLS_VERIFY"] = "1";
        if (configuration is not null)
            _variables["DOCKER_CONFIG"] = Path.Combine(_home, configuration);

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(new EngineTls(Path.Combine(_home, directory)), endpoint.Tls);
    }

    [Fact]
    public void Resolve_DirectoryForTheCertificatesAlone_DoesNotTurnTlsOn()
    {
        // Arrange
        Write("authority", "certificates", "ca.pem");
        _variables["DOCKER_CERT_PATH"] = Certificates;

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(DefaultAddress, endpoint.Address.OriginalString);
        Assert.Null(endpoint.Tls);
    }

    // The command wants the file also for an address where it does not speak TLS.
    [Theory]
    [InlineData("DOCKER_TLS_VERIFY", "tcp://build-server:2376")]
    [InlineData("DOCKER_TLS", "tcp://build-server:2376")]
    [InlineData("DOCKER_TLS_VERIFY", "unix:///var/run/docker.sock")]
    [InlineData("DOCKER_TLS_VERIFY", "")]
    public void Resolve_TlsVariableWithoutAnAuthority_ThrowsWithTheMissingFile(string variable, string host)
    {
        // Arrange
        _variables[variable] = "1";
        _variables["DOCKER_HOST"] = host;

        // Act
        var exception = Assert.Throws<DockerException>(() => Resolve());

        // Assert
        Assert.Equal(
            $"The environment variable {variable} turns on TLS, but {Path.Combine(_home, ".docker", "ca.pem")} does not exist.", exception.Message);
    }

    [Theory]
    [InlineData("npipe:////./pipe/docker_engine")]
    [InlineData("unix:///var/run/docker.sock")]
    public void Resolve_TlsVariableForAPipeOrASocket_IsIgnoredThere(string host)
    {
        // Arrange
        Write("authority", ".docker", "ca.pem");
        _variables["DOCKER_TLS_VERIFY"] = "1";
        _variables["DOCKER_HOST"] = host;

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(host, endpoint.Address.OriginalString);
        Assert.Null(endpoint.Tls);
    }

    [Fact]
    public void Resolve_TlsVariable_DoesNotConcernAContextAndAnOption()
    {
        // Arrange
        WriteContext(RemoteId, "tcp://selected:2");
        _variables["DOCKER_CONTEXT"] = "remote";
        _variables["DOCKER_TLS_VERIFY"] = "1";

        // Act
        EngineEndpoint[] endpoints = [Resolve(), Resolve("tcp://option:4")];

        // Assert
        Assert.Equal(["tcp://selected:2", "tcp://option:4"], endpoints.Select(e => e.Address.OriginalString));
        Assert.All(endpoints, e => Assert.Null(e.Tls));
    }

    // An empty directory, too, turns TLS on. Then the authorities of the system count.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Resolve_ContextWithTls_HasCertificatesOfItsOwn(bool skipVerification, bool hasDirectory)
    {
        // Arrange
        WriteConfiguration("""{"currentContext":"remote"}""");
        WriteContext(RemoteId, "tcp://build-server:2376", skipVerification: skipVerification);
        var certificates = Path.Combine(_home, ".docker", "contexts", "tls", RemoteId, "docker");
        if (hasDirectory)
            Directory.CreateDirectory(certificates);

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(new EngineTls(certificates, IsVerified: !skipVerification), endpoint.Tls);
        Assert.Equal([("DOCKER_CONTEXT", "remote")], endpoint.Origin!);
    }

    [Fact]
    public void Resolve_CertificatesOfTheOption_TurnTlsOn()
    {
        // Arrange
        Write("authority", "certificates", "ca.pem");

        // Act
        var endpoint = Resolve("tcp://build-server:2376", Certificates);

        // Assert
        Assert.Equal(new EngineTls(Certificates), endpoint.Tls);
        Assert.Null(endpoint.Origin);
    }

    // The docker command would refuse the directory.
    [Fact]
    public void Resolve_CertificatesOfTheOptionWithoutAnAuthority_ThrowsWithTheMissingFile()
    {
        // Act
        var exception = Assert.Throws<DockerException>(() => Resolve("tcp://build-server:2376", Certificates));

        // Assert
        Assert.Equal(
            $"DockerEngineOptions.CertificateDirectory turns on TLS, but {Path.Combine(Certificates, "ca.pem")} does not exist.", exception.Message);
    }

    // Only the option is free to take the port that Docker recommends for TLS. The command takes the others.
    [Theory]
    [InlineData("option", false, 2375)]
    [InlineData("option", true, 2376)]
    [InlineData("DOCKER_HOST", false, 2375)]
    [InlineData("DOCKER_HOST", true, 2375)]
    [InlineData("DOCKER_CONTEXT", false, 80)]
    [InlineData("DOCKER_CONTEXT", true, 443)]
    public void Resolve_AddressWithoutAPort_GetsThatOfItsSource(string source, bool usesTls, int port)
    {
        // Arrange
        const string address = "tcp://build-server";
        Write("authority", "certificates", "ca.pem");
        WriteContext(RemoteId, address, skipVerification: usesTls);
        _variables["DOCKER_CERT_PATH"] = Certificates;
        _variables["DOCKER_TLS_VERIFY"] = usesTls ? "1" : "";
        if (source != "option")
            _variables[source] = source == "DOCKER_HOST" ? address : "remote";

        // Act
        var endpoint = source == "option" ? Resolve(address, usesTls ? Certificates : null) : Resolve();

        // Assert
        Assert.Equal($"{address}:{port}", endpoint.Address.OriginalString);
        Assert.Equal(usesTls, endpoint.Tls is not null);
    }

    [Fact]
    public void Resolve_CertificatesOfAContextWithASocket_AreIgnored()
    {
        // Arrange
        WriteConfiguration("""{"currentContext":"remote"}""");
        WriteContext(RemoteId, "unix:///run/user/1000/docker.sock", skipVerification: true);
        Write("certificate", ".docker", "contexts", "tls", RemoteId, "docker", "ca.pem");

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal("unix:///run/user/1000/docker.sock", endpoint.Address.OriginalString);
        Assert.Null(endpoint.Tls);
    }

    [Fact]
    public void Resolve_HostWithoutAScheme_IsATcpAddress()
    {
        // Arrange
        _variables["DOCKER_HOST"] = "localhost:2375";

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal(new Uri("tcp://localhost:2375"), endpoint.Address);
    }

    // As the command writes it: with TLS the certificate of the engine has to name this host.
    [Theory]
    [InlineData("tcp://", "2375/")]
    [InlineData("tcp://:2376", "2376/")]
    [InlineData(":2376", "2376/")]
    [InlineData("tcp:///docker", "2375/docker/")]
    public void Resolve_AddressWithoutAHost_IsOnThisMachine(string address, string portAndPath)
    {
        // Arrange
        _variables["DOCKER_HOST"] = address;

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal($"http://{ThisMachine}:{portAndPath}", endpoint.HttpAddress.AbsoluteUri);
    }

    // For example from "tcp://127.0.0.1:${PORT:-0}". Nobody listens there, which the connection finds out.
    [Fact]
    public void Resolve_PortZero_IsNoMissingPort()
    {
        // Arrange
        _variables["DOCKER_HOST"] = "tcp://127.0.0.1:0";

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal("http://127.0.0.1:0/", endpoint.HttpAddress.AbsoluteUri);
    }

    // In cmd, "set DOCKER_HOST=:2376 && ..." leaves a space at the end, and "set DOCKER_HOST= && ..." nothing but a space.
    [Fact]
    public void Resolve_HostWithSpacesAround_IsTheAddressBetweenThem()
    {
        // Arrange
        _variables["DOCKER_HOST"] = " :2376 ";

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal($"The address tcp://{ThisMachine}:2376 comes from the environment variable DOCKER_HOST.", endpoint.ToString());
        Assert.Equal([("DOCKER_HOST", " :2376 ")], endpoint.Origin!);
    }

    [Fact]
    public void Resolve_BlankHost_IsTheDefaultAddressAndNotThatOfTheContext()
    {
        // Arrange
        WriteContext(DesktopLinuxId, "tcp://current:1");
        WriteConfiguration("""{"currentContext":"desktop-linux"}""");
        _variables["DOCKER_HOST"] = " ";

        // Act
        var endpoint = Resolve();

        // Assert
        Assert.Equal($"The address {DefaultAddress} comes from the defaults of Docker.", endpoint.ToString());
        Assert.Equal([("DOCKER_CONTEXT", "default")], endpoint.Origin!);
    }

    [Fact]
    public void Resolve_HostThatIsNoAddress_ThrowsWithItsSource()
    {
        // Arrange
        _variables["DOCKER_HOST"] = "tcp://:2375:";

        // Act
        var exception = Assert.Throws<DockerException>(() => Resolve());

        // Assert
        Assert.Equal("'tcp://:2375:' from the environment variable DOCKER_HOST is not the address of a Docker engine.", exception.Message);
    }

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private EngineEndpoint Resolve(string? option = null, string? certificates = null) =>
        new EngineEndpointResolver(name => _variables.GetValueOrDefault(name), _home).Resolve(
            new DockerEngineOptions { Endpoint = option is null ? null : new Uri(option), CertificateDirectory = certificates, Log = _log.Add });

    private void WriteConfiguration(string json, string directory = ".docker") => Write(json, directory, "config.json");

    private void WriteContext(string id, string host, string directory = ".docker", bool skipVerification = false) => Write(
        $$$$"""{"Name":"any","Metadata":{},"Endpoints":{"docker":{"SkipTLSVerify":{{{{(skipVerification ? "true" : "false")}}}},"Host":"{{{{host}}}}"}}}""",
        directory, "contexts", "meta", id, "meta.json");

    // Lets nobody read the file: another program has it open until the result is disposed, or this user has no permission.
    private FileStream? Close(bool isInUse, params string[] path)
    {
        var file = Path.Combine([_home, .. path]);
        if (isInUse)
            return File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        if (OperatingSystem.IsWindows())
        {
            var security = new FileSecurity();
            security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny));
            new FileInfo(file).SetAccessControl(security);
        }
        else
        {
            Assert.SkipWhen(Environment.IsPrivilegedProcess, "The root user may read every file.");
            File.SetUnixFileMode(file, UnixFileMode.None);
        }

        return null;
    }

    private void Write(string text, params string[] path)
    {
        var file = Path.Combine([_home, .. path]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
