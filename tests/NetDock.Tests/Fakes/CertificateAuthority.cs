using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NetDock.Tests.Fakes;

/// <summary>Issues the certificates of a test. All of them end tomorrow.</summary>
internal sealed class CertificateAuthority
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <param name="name">For example <c>CN=authority</c>.</param>
    /// <param name="parent">Issues the certificate of this authority. Without it this is a root.</param>
    public CertificateAuthority(string name = "CN=authority", CertificateAuthority? parent = null)
    {
        var request = new CertificateRequest(name, _key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, false, 0, critical: true));
        Certificate = request.Create(
            parent?.Certificate.SubjectName ?? request.SubjectName, X509SignatureGenerator.CreateForECDsa((parent ?? this)._key), Start, End, Serial);
    }

    public X509Certificate2 Certificate { get; }

    public string Pem => Certificate.ExportCertificatePem();

    private static DateTimeOffset Start => DateTimeOffset.UtcNow.AddDays(-2);

    private static DateTimeOffset End => DateTimeOffset.UtcNow.AddDays(1);

    private static byte[] Serial => RandomNumberGenerator.GetBytes(8);

    /// <returns>The certificate of a client, without its key.</returns>
    public X509Certificate2 Issue(string name, AsymmetricAlgorithm key) => Issue(
        key is RSA rsa
            ? new CertificateRequest(name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new CertificateRequest(name, (ECDsa)key, HashAlgorithmName.SHA256),
        End);

    /// <returns>The certificate of a server with its key.</returns>
    /// <param name="hosts">The names and addresses under which clients reach it.</param>
    public X509Certificate2 IssueForServer(IEnumerable<string> hosts, DateTimeOffset? end = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=engine", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        foreach (var host in hosts)
        {
            if (IPAddress.TryParse(host, out var address))
                names.AddIpAddress(address);
            else
                names.AddDnsName(host);
        }

        request.CertificateExtensions.Add(names.Build());
        using var certificate = Issue(request, end ?? End).CopyWithPrivateKey(key);
        // Windows uses no key for TLS that was never in a file.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), password: null);
    }

    private X509Certificate2 Issue(CertificateRequest request, DateTimeOffset end) =>
        request.Create(Certificate.SubjectName, X509SignatureGenerator.CreateForECDsa(_key), Start, end, Serial);
}
