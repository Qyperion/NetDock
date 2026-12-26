namespace NetDock.Engine;

/// <summary>How to speak TLS with an engine behind a TCP port.</summary>
/// <param name="CertificateDirectory">The full path of the directory with the files.</param>
/// <param name="IsVerified">Whether the engine has to have a valid certificate. Only the settings of Docker can turn that off.</param>
internal sealed record EngineTls(string CertificateDirectory, bool IsVerified = true)
{
    /// <summary>The authorities that may have issued the certificate of the engine. Without this file those of the system
    /// count.</summary>
    public string AuthorityFile => Path.Combine(CertificateDirectory, "ca.pem");

    /// <summary>The certificate for an engine that wants one, and after it those of its issuers.</summary>
    public string CertificateFile => Path.Combine(CertificateDirectory, "cert.pem");

    /// <summary>The key of <see cref="CertificateFile"/>. As for the <c>docker</c> command, neither file counts without the
    /// other.</summary>
    public string KeyFile => Path.Combine(CertificateDirectory, "key.pem");

    /// <summary>The environment variable that turns this on.</summary>
    public string Switch => IsVerified ? "DOCKER_TLS_VERIFY" : "DOCKER_TLS";

    /// <summary>The environment variables that make the <c>docker</c> command do the same.</summary>
    public IReadOnlyList<(string Name, string Value)> Variables => [(Switch, "1"), ("DOCKER_CERT_PATH", CertificateDirectory)];
}
