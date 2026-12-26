using NetDock.Engine;
using NetDock.Tests.Fakes;

using System.Security.Cryptography;

namespace NetDock.Tests.Engine;

/// <summary>Files that cannot be used. Those that can are in <see cref="TlsHandlerTests"/>.</summary>
public sealed class EngineCertificatesTests : IDisposable
{
    // As openssl writes it. .NET can only write the other form.
    private const string EncryptedPkcs1 =
        """
        -----BEGIN RSA PRIVATE KEY-----
        Proc-Type: 4,ENCRYPTED
        DEK-Info: AES-256-CBC,0F1E2D3C4B5A69788796A5B4C3D2E1F0

        AAAA
        -----END RSA PRIVATE KEY-----
        """;

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly EngineTls _tls = new(Directory.CreateTempSubdirectory("certificates-").FullName);

    public EngineCertificatesTests()
    {
        var authority = new CertificateAuthority();
        File.WriteAllText(_tls.AuthorityFile, authority.Pem);
        File.WriteAllText(_tls.CertificateFile, authority.Issue("CN=client", _key).ExportCertificatePem());
        File.WriteAllText(_tls.KeyFile, _key.ExportPkcs8PrivateKeyPem());
    }

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_tls.CertificateDirectory, recursive: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a certificate")]
    public void Constructor_AuthorityFileWithoutACertificate_Throws(string text)
    {
        // Arrange
        File.WriteAllText(_tls.AuthorityFile, text);

        // Act
        var exception = Assert.Throws<DockerException>(() => new EngineCertificates(_tls));

        // Assert
        Assert.Equal($"Cannot read {_tls.AuthorityFile}: There is no certificate in it.", exception.Message);
    }

    [Fact]
    public void Constructor_DamagedAuthorityFile_ThrowsWithTheReasonOfTheSystem()
    {
        // Arrange
        File.AppendAllText(_tls.AuthorityFile, "\n-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----\n");

        // Act
        var exception = Assert.Throws<DockerException>(() => new EngineCertificates(_tls));

        // Assert
        Assert.Equal($"Cannot read {_tls.AuthorityFile}: {exception.InnerException!.Message}", exception.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Constructor_EncryptedKey_ThrowsWithWhatToDo(bool isPkcs1)
    {
        // Arrange
        var parameters = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, iterationCount: 1);
        File.WriteAllText(_tls.KeyFile, isPkcs1 ? EncryptedPkcs1 : _key.ExportEncryptedPkcs8PrivateKeyPem("password", parameters));

        // Act
        var exception = Assert.Throws<DockerException>(() => new EngineCertificates(_tls));

        // Assert
        Assert.Equal(
            $"Cannot read {_tls.CertificateFile} with {_tls.KeyFile}: "
            + "The key is encrypted. Give Docker one without a password, as 'openssl pkey' writes it.",
            exception.Message);
    }

    [Theory]
    [InlineData("cert.pem", "damaged")]
    [InlineData("key.pem", "damaged")]
    [InlineData("key.pem", "of another certificate")]
    public void Constructor_CertificateAndKeyThatDoNotFit_ThrowsWithBothFiles(string file, string text)
    {
        // Arrange
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(Path.Combine(_tls.CertificateDirectory, file), text == "damaged" ? text : other.ExportPkcs8PrivateKeyPem());

        // Act
        var exception = Assert.Throws<DockerException>(() => new EngineCertificates(_tls));

        // Assert
        Assert.Equal($"Cannot read {_tls.CertificateFile} with {_tls.KeyFile}: {exception.InnerException!.Message}", exception.Message);
    }

    [Fact]
    public void Constructor_FileInUse_ThrowsWithItsName()
    {
        // Arrange
        using var _ = File.Open(_tls.AuthorityFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        var exception = Assert.Throws<DockerException>(() => new EngineCertificates(_tls));

        // Assert
        Assert.StartsWith($"Cannot read {_tls.AuthorityFile}: ", exception.Message, StringComparison.Ordinal);
    }
}
