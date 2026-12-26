using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>Makes an engine behind a pipe or a socket one behind a TCP port that speaks TLS and wants a certificate from its
/// clients, as with <c>dockerd --tlsverify</c>.</summary>
internal sealed class TlsProxy : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly DirectoryInfo _files = Directory.CreateTempSubdirectory("certificates-");
    // It has issued itself, so it is that of the engine, that of the client and that of the authority of both.
    private readonly X509Certificate2 _certificate;
    private readonly Uri _engine;
    private readonly Task _running;

    public TlsProxy(DockerEngine engine)
    {
        _engine = engine.Endpoint.Address;
        _certificate = CreateCertificate();
        _listener.Start();
        _running = RunAsync();
    }

    public string Address => $"tcp://{_listener.LocalEndpoint}";

    /// <summary>The directory with <c>ca.pem</c>, <c>cert.pem</c> and <c>key.pem</c>.</summary>
    public string CertificateDirectory => _files.FullName;

    /// <summary>What <c>docker context create --docker</c> needs for this address.</summary>
    public string ContextOptions => $"host={Address},ca={PathOf("ca.pem")},cert={PathOf("cert.pem")},key={PathOf("key.pem")}";

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
        _listener.Dispose();
        _certificate.Dispose();
        _files.Delete(recursive: true);
    }

    private X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=test", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllText(PathOf("ca.pem"), certificate.ExportCertificatePem());
        File.WriteAllText(PathOf("cert.pem"), certificate.ExportCertificatePem());
        File.WriteAllText(PathOf("key.pem"), key.ExportPkcs8PrivateKeyPem());
        // Windows uses no key for TLS that was never in a file.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), password: null);
    }

    private string PathOf(string file) => Path.Combine(_files.FullName, file);

    private async Task RunAsync()
    {
        var served = new List<Task>();
        try
        {
            while (true)
                served.Add(ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token)));
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException { SocketErrorCode: SocketError.OperationAborted })
        {
            // The test is over. .NET tells it in the second way when that happens just as the accepting begins.
        }

        await Task.WhenAll(served);
    }

    private async Task ServeAsync(TcpClient connection)
    {
        using var _ = connection;
        await using var client = new SslStream(connection.GetStream());
        try
        {
            await client.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate,
                ClientCertificateRequired = true,
                RemoteCertificateValidationCallback = (_, certificate, _, _) => _certificate.Equals(certificate),
            });
            await using var engine = await ConnectAsync();
            // Whoever closes the connection first ends it.
            await await Task.WhenAny(client.CopyToAsync(engine, _stop.Token), engine.CopyToAsync(client, _stop.Token));
            // If the client has just left, .NET on Linux throws an exception of an internal type.
            await Record.ExceptionAsync(client.ShutdownAsync);
        }
        catch (Exception exception) when (exception is IOException or AuthenticationException or OperationCanceledException)
        {
            // The client went away or was refused, or the test is over.
        }
    }

    private async Task<Stream> ConnectAsync()
    {
        if (_engine.Scheme == "npipe")
        {
            var pipe = new NamedPipeClientStream(".", _engine.Segments[^1], PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync();
            return pipe;
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(_engine.LocalPath));
        return new NetworkStream(socket, ownsSocket: true);
    }
}
