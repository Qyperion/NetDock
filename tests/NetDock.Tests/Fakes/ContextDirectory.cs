using System.Security.Cryptography;
using System.Text;

namespace NetDock.Tests.Fakes;

/// <summary>A directory for <c>DOCKER_CONFIG</c> with Docker contexts of the test.</summary>
internal sealed class ContextDirectory : IDisposable
{
    public string FullPath { get; } = Directory.CreateTempSubdirectory("docker-config-").FullName;

    /// <summary>Creates a context or changes it.</summary>
    /// <param name="usesTls">Whether it has a directory for certificates, which turns TLS on.</param>
    public void Write(string name, string address, bool usesTls = false)
    {
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        var directory = Directory.CreateDirectory(Path.Combine(FullPath, "contexts", "meta", id)).FullName;
        File.WriteAllText(
            Path.Combine(directory, "meta.json"),
            $$$$"""{"Name":"{{{{name}}}}","Endpoints":{"docker":{"SkipTLSVerify":false,"Host":"{{{{address}}}}"}}}""");

        var certificates = Path.Combine(FullPath, "contexts", "tls", id, "docker");
        if (usesTls)
            Directory.CreateDirectory(certificates);
        else if (Directory.Exists(certificates))
            Directory.Delete(certificates);
    }

    public void Delete() => Directory.Delete(FullPath, recursive: true);

    public void Dispose()
    {
        if (Directory.Exists(FullPath))
            Delete();
    }
}
