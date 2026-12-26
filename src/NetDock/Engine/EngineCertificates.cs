using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NetDock.Engine;

/// <summary>The certificates in the files of an <see cref="EngineTls"/>.</summary>
internal sealed class EngineCertificates : IDisposable
{
    /// <exception cref="DockerException">A file is damaged or cannot be read.</exception>
    public EngineCertificates(EngineTls tls)
    {
        if (File.Exists(tls.AuthorityFile))
            Authorities = Read(tls.AuthorityFile, () => ReadAuthorities(tls.AuthorityFile));

        if (File.Exists(tls.CertificateFile) && File.Exists(tls.KeyFile))
            Client = Read($"{tls.CertificateFile} with {tls.KeyFile}", () => ReadClient(tls));
    }

    /// <summary>Null when those of the system count.</summary>
    public X509Certificate2Collection? Authorities { get; }

    /// <summary>The certificate for an engine that wants one, with its key and its issuers. Null when there is none.</summary>
    public SslStreamCertificateContext? Client { get; }

    public void Dispose()
    {
        foreach (var authority in Authorities ?? [])
            authority.Dispose();

        // Until then Windows keeps the key in a file of the user.
        Client?.TargetCertificate.Dispose();
    }

    private static X509Certificate2Collection ReadAuthorities(string file)
    {
        var authorities = new X509Certificate2Collection();
        authorities.ImportFromPemFile(file);
        return authorities.Count > 0 ? authorities : throw new CryptographicException("There is no certificate in it.");
    }

    private static SslStreamCertificateContext ReadClient(EngineTls tls)
    {
        var certificates = File.ReadAllText(tls.CertificateFile);
        var key = File.ReadAllText(tls.KeyFile);
        // .NET would say that there is no key.
        if (key.Contains("ENCRYPTED", StringComparison.Ordinal))
            throw new CryptographicException("The key is encrypted. Give Docker one without a password, as 'openssl pkey' writes it.");

        using var client = X509Certificate2.CreateFromPem(certificates, key);
        var issuers = new X509Certificate2Collection();
        issuers.ImportFromPem(certificates);
        return SslStreamCertificateContext.Create(
            // Windows uses no key for TLS that comes from a PEM file.
            X509CertificateLoader.LoadPkcs12(client.Export(X509ContentType.Pkcs12), password: null),
            issuers,
            offline: true);
    }

    private static T Read<T>(string files, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new DockerException($"Cannot read {files}: {exception.Message}", exception);
        }
    }
}
