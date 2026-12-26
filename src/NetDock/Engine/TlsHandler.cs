using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace NetDock.Engine;

/// <summary>Carries HTTP over TLS. When the engine and this machine do not accept each other, the failure says why.</summary>
internal sealed class TlsHandler : DelegatingHandler
{
    private readonly EngineTls _tls;
    private readonly EngineCertificates _certificates;

    // What the connections so far have shown.
    private volatile string? _problem;
    private volatile bool _wantsCertificate;
    private volatile bool _hasAnswered;

    /// <param name="handler">Carries the requests. This one disposes it.</param>
    /// <param name="tls">Whose certificates to use.</param>
    /// <param name="connections">What opens the connections for <paramref name="handler"/>.</param>
    /// <exception cref="DockerException">A certificate cannot be read.</exception>
    public TlsHandler(HttpMessageHandler handler, EngineTls tls, params ReadOnlySpan<SocketsHttpHandler> connections)
        : base(handler)
    {
        _tls = tls;
        _certificates = new EngineCertificates(tls);

        // As in the docker command, nobody else is asked about a certificate.
        var policy = new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true };
        if (_certificates.Authorities is { } authorities)
        {
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.AddRange(authorities);
        }

        var options = new SslClientAuthenticationOptions
        {
            CertificateChainPolicy = policy,
            RemoteCertificateValidationCallback = IsAccepted,
            ClientCertificateContext = _certificates.Client,
            // .NET asks before the handshake and, when the engine wants a certificate, again with that of the engine.
            LocalCertificateSelectionCallback = _certificates.Client is null
                ? (_, _, _, engine, _) =>
                {
                    _wantsCertificate |= engine is not null;
                    return null!;
                }
            : null,
        };
        foreach (var opener in connections)
            opener.SslOptions = options;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            _hasAnswered = true;
            return response;
        }
        catch (HttpRequestException exception) when (Explain(exception) is { } reason)
        {
            throw new HttpRequestException(HttpRequestError.SecureConnectionError, reason, exception);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _certificates.Dispose();
    }

    private bool IsAccepted(object connection, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        _problem = errors switch
        {
            _ when !_tls.IsVerified => null,
            SslPolicyErrors.None => null,
            SslPolicyErrors.RemoteCertificateNameMismatch =>
                $"the certificate of the engine is for {GetHosts(certificate!)} and not for {ToEntry(((SslStream)connection).TargetHostName)}",
            _ => Describe(chain!.ChainStatus),
        };
        return _problem is null;
    }

    private static string GetHosts(X509Certificate certificate)
    {
        var hosts = ((X509Certificate2)certificate).Extensions.OfType<X509SubjectAlternativeNameExtension>()
            .SelectMany(e => e.EnumerateDnsNames().Select(n => $"DNS:{n}").Concat(e.EnumerateIPAddresses().Select(a => ToEntry($"{a}"))))
            .ToArray();
        return hosts.Length > 0 ? string.Join(", ", hosts) : certificate.Subject;
    }

    // As openssl writes it. An IP address does not count if the certificate has it as a DNS name.
    private static string ToEntry(string host) => $"{(IPAddress.TryParse(host, out _) ? "IP" : "DNS")}:{host}";

    private string Describe(X509ChainStatus[] problems)
    {
        // The last one tells of another authority with the same name.
        const X509ChainStatusFlags foreign =
            X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.NotSignatureValid;
        if (problems.All(p => (p.Status & foreign) == 0))
            return $"the certificate of the engine is not valid: {string.Join(' ', problems.Select(p => p.StatusInformation.Trim()))}";

        var place = _certificates.Authorities is null ? "of this system" : $"in {_tls.AuthorityFile}";
        return $"the certificate of the engine does not come from a root authority {place}";
    }

    // Null if TLS is not the reason.
    private string? Explain(HttpRequestException exception)
    {
        var isHandshake = exception.HttpRequestError == HttpRequestError.SecureConnectionError;
        var cause = exception.GetBaseException();
        if (isHandshake && _problem is not null)
            return _problem;

        // Something came that is no TLS. Every other end of a handshake has a cause of another type.
        if (isHandshake && cause is AuthenticationException)
            return "the engine does not speak TLS";

        // With TLS 1.3 an engine refuses a client only after the handshake, in place of its first answer.
        var isRefusal = !isHandshake && !_hasAnswered && exception.HttpRequestError is HttpRequestError.Unknown or HttpRequestError.ResponseEnded;
        if ((isHandshake || isRefusal) && _wantsCertificate)
            return $"the engine wants a client certificate, and {_tls.CertificateDirectory} does not have both cert.pem and key.pem";

        if (isRefusal && _certificates.Client is not null)
            return $"the engine may not accept the certificate {_tls.CertificateFile}: {cause.Message}";

        if (!isHandshake)
            return null;

        // An engine that is still starting, or a port without one, closes the connection in the same way.
        var suspicion = _certificates.Client is null || _hasAnswered
            ? ""
            : $" If the engine runs, it may not accept the certificate {_tls.CertificateFile}.";
        return $"the TLS handshake failed: {cause.Message.TrimEnd('.')}.{suspicion}";
    }
}
