using NetDock.Containers;
using NetDock.Engine;
using NetDock.Logs;
using NetDock.Tests.Fakes;

using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NetDock.Tests.Engine;

public sealed class TlsHandlerTests : IDisposable
{
    private static readonly EngineRequest Create = new(HttpMethod.Post, "containers/create", "create container 'db'");

    private static int _hosts;

    // Windows offers a host only the TLS version of the last session with it, so every test has a host of its own. macOS does not
    // need that, and by itself it has only one loopback address.
    private readonly string _host = OperatingSystem.IsMacOS() ? "127.0.0.1" : $"127.0.1.{Interlocked.Increment(ref _hosts)}";
    private readonly CertificateAuthority _authority = new();
    private readonly string _directory = Directory.CreateTempSubdirectory("certificates-").FullName;

    // The certificates that the engine got from its last client.
    private string[] _received = [];

    public TlsHandlerTests() => Write("ca.pem", _authority.Pem);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(SslProtocols.Tls12, "RSA PRIVATE KEY")]
    [InlineData(SslProtocols.Tls13, "RSA PRIVATE KEY")]
    [InlineData(SslProtocols.Tls12, "EC PRIVATE KEY")]
    [InlineData(SslProtocols.Tls13, "PRIVATE KEY")]
    public async Task ConnectAsync_EngineThatWantsACertificate_GetsTheOneOfTheDirectory(SslProtocols version, string form)
    {
        // Arrange
        using var rsa = RSA.Create(2048);
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Write("cert.pem", _authority.Issue("CN=client", form.StartsWith("RSA", StringComparison.Ordinal) ? rsa : ec).ExportCertificatePem());
        Write("key.pem", form switch
        {
            "RSA PRIVATE KEY" => rsa.ExportRSAPrivateKeyPem(),
            "EC PRIVATE KEY" => ec.ExportECPrivateKeyPem(),
            _ => ec.ExportPkcs8PrivateKeyPem(),
        });
        await using var server = StartEngine(version, wantsCertificate: true);

        // Act
        await using var engine = await ConnectAsync(server);
        await engine.Client.SendAsync(Create, CancellationToken.None);

        // Assert
        Assert.Equal(["CN=client"], _received);
        Assert.Equal(["GET /version", "POST /v1.44/containers/create"], server.Requests);
        Assert.Equal(_host, engine.Host);
    }

    // The engine knows only the root.
    [Fact]
    public async Task ConnectAsync_CertificateWithAnIntermediateOne_SendsBoth()
    {
        // Arrange
        var intermediate = new CertificateAuthority("CN=intermediate authority of a NetDock test", _authority);
        WriteClient(intermediate, intermediate.Pem);
        await using var server = StartEngine(wantsCertificate: true);

        // Act
        try
        {
            await using var engine = await ConnectAsync(server);
        }
        finally
        {
            RemoveFromTheStoreOfWindows(intermediate.Certificate);
        }

        // Assert
        Assert.Equal(["CN=client", intermediate.Certificate.Subject], _received);
    }

    [Theory]
    [InlineData(SslProtocols.Tls12, null)]
    [InlineData(SslProtocols.Tls13, null)]
    [InlineData(SslProtocols.Tls13, "cert.pem")]
    [InlineData(SslProtocols.Tls13, "key.pem")]
    public async Task ConnectAsync_EngineThatWantsACertificateButThereIsNone_ThrowsWithWhatIsMissing(SslProtocols version, string? onlyFile)
    {
        // Arrange
        if (onlyFile is not null)
            Write(onlyFile, "");

        await using var server = StartEngine(version, wantsCertificate: true);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ConnectAsync(server));

        // Assert
        AssertReason($"the engine wants a client certificate, and {_directory} does not have both cert.pem and key.pem.", server, exception);
    }

    [Fact]
    public async Task ConnectAsync_EngineThatWantsNoCertificate_NeedsNone()
    {
        // Arrange
        await using var server = StartEngine();

        // Act
        await using var engine = await ConnectAsync(server);

        // Assert
        Assert.Equal(["GET /version"], server.Requests);
    }

    // With TLS 1.2 on Linux this ends the handshake, and otherwise it comes in place of the first answer.
    [Theory]
    [InlineData(SslProtocols.Tls12)]
    [InlineData(SslProtocols.Tls13)]
    public async Task ConnectAsync_EngineThatRefusesTheCertificate_ThrowsWithItsFile(SslProtocols version)
    {
        // Arrange
        WriteClient(new CertificateAuthority("CN=another authority"));
        await using var server = StartEngine(version, wantsCertificate: true);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ConnectAsync(server));

        // Assert
        Assert.Contains(
            $" may not accept the certificate {Path.Combine(_directory, "cert.pem")}", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            $". The address {server.Address.OriginalString} comes from DockerEngineOptions.Endpoint.", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CN=another authority")]
    // Docker in Docker creates a new authority of the same name for every container.
    [InlineData("CN=authority")]
    public async Task ConnectAsync_CertificateOfAnotherAuthority_Throws(string name)
    {
        // Arrange
        await using var server = StartEngine(certificate: new CertificateAuthority(name).IssueForServer([_host]));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ConnectAsync(server));

        // Assert
        AssertReason(
            $"the certificate of the engine does not come from a root authority in {Path.Combine(_directory, "ca.pem")}.", server, exception);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task ConnectAsync_CertificateForOtherHosts_ThrowsWithThem()
    {
        // Arrange
        await using var server = StartEngine(certificate: _authority.IssueForServer(["build-server", "127.0.0.2"]));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ConnectAsync(server));

        // Assert
        AssertReason($"the certificate of the engine is for DNS:build-server, IP:127.0.0.2 and not for IP:{_host}.", server, exception);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task ConnectAsync_ExpiredCertificate_ThrowsWithTheReasonOfTheSystem()
    {
        // Arrange
        await using var server = StartEngine(certificate: _authority.IssueForServer([_host], end: DateTimeOffset.UtcNow.AddDays(-1)));

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ConnectAsync(server));

        // Assert
        Assert.StartsWith(
            "Docker failed to tell its version: the certificate of the engine is not valid: ", exception.Message, StringComparison.Ordinal);
        Assert.Empty(server.Requests);
    }

    // Only a context can be without the file.
    [Fact]
    public async Task ConnectAsync_NoAuthorityFile_TrustsOnlyThoseOfTheSystem()
    {
        // Arrange
        File.Delete(Path.Combine(_directory, "ca.pem"));
        await using var server = StartEngine();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ConnectAsync(server, new EngineTls(_directory)));

        // Assert
        Assert.Contains(
            ": the certificate of the engine does not come from a root authority of this system. ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectAsync_VerificationIsOff_AcceptsEveryCertificate()
    {
        // Arrange
        var stranger = new CertificateAuthority("CN=another authority").IssueForServer(["build-server"], end: DateTimeOffset.UtcNow.AddDays(-1));
        await using var server = StartEngine(certificate: stranger);

        // Act
        await using var engine = await ConnectAsync(server, new EngineTls(_directory, IsVerified: false));

        // Assert
        Assert.Equal(["GET /version"], server.Requests);
    }

    // What an engine without TLS answers.
    [Fact]
    public async Task ConnectAsync_EngineWithoutTls_Throws()
    {
        // Arrange
        await using var server = EngineServer.Start("tcp", async connection =>
        {
            await connection.WriteAsync("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n400 Bad Request");
            await connection.KeepSilentAsync();
        });

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ConnectAsync(server));

        // Assert
        AssertReason("the engine does not speak TLS.", server, exception);
    }

    // An engine does that when it does not accept the certificate, and so does the port of one that is still starting.
    [Fact]
    public async Task ConnectAsync_ConnectionClosesInTheHandshakeWithACertificate_TellsBothReasons()
    {
        // Arrange
        WriteClient(_authority);
        await using var server = EngineServer.Start("tcp", _ => Task.CompletedTask);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ConnectAsync(server));

        // Assert
        Assert.StartsWith("Docker failed to tell its version: the TLS handshake failed: ", exception.Message, StringComparison.Ordinal);
        Assert.Contains(
            $". If the engine runs, it may not accept the certificate {Path.Combine(_directory, "cert.pem")}. The address ",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectAsync_ConnectionClosesInTheHandshake_ThrowsWithoutASuspicion()
    {
        // Arrange
        await using var server = EngineServer.Start("tcp", _ => Task.CompletedTask);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ConnectAsync(server));

        // Assert
        Assert.StartsWith("Docker failed to tell its version: the TLS handshake failed: ", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(" comes from DockerEngineOptions.Endpoint.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_ManyRequestsAtOnce_AreAllAnswered()
    {
        // Arrange
        WriteClient(_authority);
        await using var server = StartEngine(wantsCertificate: true);
        await using var engine = await ConnectAsync(server);

        // Act
        await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => engine.Client.SendAsync(Create, CancellationToken.None)));

        // Assert
        Assert.Equal(65, server.Requests.Count);
    }

    // .NET goes on opening it and gives it to the next request.
    [Fact]
    public async Task SendAsync_ConnectionOfACancelledRequest_CarriesNoUpload()
    {
        // Arrange
        const string refusal = """{"message":"no space left on device"}""";
        var isConnecting = new TaskCompletionSource();
        var mayConnect = new TaskCompletionSource();
        await using var server = StartEngine(
            serve: async connection =>
            {
                if (await connection.ReadRequestAsync() is null)
                    return;

                await connection.AnswerAsync(refusal, "500 Internal Server Error");
                await connection.CloseWithUnreadRequestAsync();
            },
            beforeHandshake: () =>
            {
                isConnecting.TrySetResult();
                return mayConnect.Task;
            });
        var endpoint = new EngineEndpoint(server.Address, "a test") { Tls = new EngineTls(_directory) };
        using var client = new EngineClient(EngineTransport.CreateHandler(endpoint), new DockerEngineOptions(), endpoint);
        using var cancellation = new CancellationTokenSource();
        var cancelled = client.SendAsync(Create, cancellation.Token);
        await isConnecting.Task.WaitAsync(Eventually.Limit);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        // Act
        var upload = client.SendAsync(
            new EngineRequest(HttpMethod.Put, "containers/c1/archive", "write '/data/big' in container 'db'")
            {
                Content = new StreamContent(new PieceStream(new byte[32 * 1024 * 1024])),
            },
            CancellationToken.None);
        mayConnect.SetResult();
        var exception = await Assert.ThrowsAsync<DockerException>(() => upload.WaitAsync(Eventually.Limit));

        // Assert
        Assert.Equal("Docker failed to write '/data/big' in container 'db': no space left on device", exception.Message);
        Assert.Equal(["PUT /containers/c1/archive"], server.Requests);
    }

    // The engine has accepted the certificate by then.
    [Fact]
    public async Task SendAsync_ConnectionClosesAfterAnEarlierAnswer_DoesNotBlameTheCertificate()
    {
        // Arrange
        WriteClient(_authority);
        await using var server = StartEngine(wantsCertificate: true, serve: async connection =>
        {
            if (await connection.ReadRequestAsync() == "GET /version")
                await connection.AnswerVersionAsync();
        });
        await using var engine = await ConnectAsync(server);

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => engine.Client.SendAsync(Create, CancellationToken.None));

        // Assert
        Assert.DoesNotContain("certificate", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(" The engine may have carried out the request all the same.", exception.Message, StringComparison.Ordinal);
        Assert.Equal(["GET /version", "POST /v1.44/containers/create"], server.Requests);
    }

    [Fact]
    public async Task DisposeAsync_LogIsStillFollowed_EndsTheReading()
    {
        // Arrange
        await using var server = StartEngine(serve: async connection =>
        {
            if (await connection.ReadRequestAsync() == "GET /version")
            {
                await connection.AnswerVersionAsync();
                return;
            }

            await connection.BeginAnswerAsync();
            await connection.WriteAsync("6\r\nfirst\n\r\n");
            await connection.KeepSilentAsync();
        });
        var engine = await ConnectAsync(server);
        var log = new DockerContainer(engine, "c1", "db").ReadLogsAsync(new LogOptions { Follow = true }).GetAsyncEnumerator();
        await log.MoveNextAsync();
        var nextLine = log.MoveNextAsync().AsTask();

        // Act
        await engine.DisposeAsync();

        // Assert
        var exception = await Assert.ThrowsAsync<DockerException>(() => nextLine.WaitAsync(Eventually.Limit));
        Assert.Equal("Docker failed to read the log of container 'db': the connection was disposed.", exception.Message);
    }

    // Until then Windows keeps the key in a file of the user.
    [Fact]
    public void Dispose_Certificates_AreDisposedToo()
    {
        // Arrange
        WriteClient(_authority);
        var sockets = new SocketsHttpHandler();
        var handler = new TlsHandler(sockets, new EngineTls(_directory), sockets);
        var client = sockets.SslOptions.ClientCertificateContext!.TargetCertificate;
        var authority = Assert.Single(sockets.SslOptions.CertificateChainPolicy!.CustomTrustStore);

        // Act
        handler.Dispose();

        // Assert
        Assert.Equal(IntPtr.Zero, client.Handle);
        Assert.Equal(IntPtr.Zero, authority.Handle);
    }

    private static void AssertReason(string reason, EngineServer server, DockerException exception)
    {
        Assert.Null(exception.StatusCode);
        Assert.Equal(
            $"Docker failed to tell its version: {reason} The address {server.Address.OriginalString} comes from DockerEngineOptions.Endpoint.",
            exception.Message);
    }

    // .NET puts it there, because Windows sends only what it finds there: for the whole machine if it may, otherwise for this user.
    private static void RemoveFromTheStoreOfWindows(X509Certificate2 certificate)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var store = new X509Store(
            StoreName.CertificateAuthority, Environment.IsPrivilegedProcess ? StoreLocation.LocalMachine : StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Remove(certificate);
    }

    private static Task<DockerEngine> ConnectAsync(EngineServer server, EngineTls tls) => DockerEngine.ConnectAsync(
        new EngineEndpoint(server.Address, "a test") { Tls = tls }, new DockerEngineOptions(), CancellationToken.None);

    private Task<DockerEngine> ConnectAsync(EngineServer server) =>
        DockerEngine.ConnectAsync(new DockerEngineOptions { Endpoint = server.Address, CertificateDirectory = _directory });

    private EngineServer StartEngine(
        SslProtocols version = SslProtocols.None,
        X509Certificate2? certificate = null,
        bool wantsCertificate = false,
        Func<EngineServerConnection, Task>? serve = null,
        Func<Task>? beforeHandshake = null)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS() && version == SslProtocols.Tls13, "SslStream has no TLS 1.3 on macOS.");
        var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        policy.CustomTrustStore.Add(_authority.Certificate);
        var tls = new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate ?? _authority.IssueForServer([_host]),
            EnabledSslProtocols = version,
            ClientCertificateRequired = wantsCertificate,
            CertificateChainPolicy = policy,
            RemoteCertificateValidationCallback = (_, client, chain, errors) =>
            {
                _received = client is null ? [] : [client.Subject, .. chain!.ChainPolicy.ExtraStore.Select(c => c.Subject)];
                return !wantsCertificate || errors == SslPolicyErrors.None;
            },
        };
        return EngineServer.Start("tcp", serve ?? EngineServer.AnswerAsync, tls, _host, beforeHandshake);
    }

    private void WriteClient(CertificateAuthority authority, string issuers = "")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Write("cert.pem", $"{authority.Issue("CN=client", key).ExportCertificatePem()}\n{issuers}");
        Write("key.pem", key.ExportPkcs8PrivateKeyPem());
    }

    private void Write(string file, string text) => File.WriteAllText(Path.Combine(_directory, file), text);
}
