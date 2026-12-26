using NetDock.Engine;

namespace NetDock.Cli;

/// <summary>The file into which <c>docker build</c> writes the id of the image.</summary>
/// <param name="operation">See <see cref="EngineRequest.Operation"/>.</param>
/// <param name="log">Learns when the file cannot be deleted.</param>
/// <exception cref="DockerException">The directory for it cannot be created.</exception>
internal sealed class ImageIdFile(string operation, Action<string> log) : IDisposable
{
    private readonly DirectoryInfo _directory = CreateDirectory(operation);

    public string FullPath => Path.Combine(_directory.FullName, "image-id");

    /// <exception cref="DockerException">The command has written no id, or it cannot be read.</exception>
    public async Task<string> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (File.Exists(FullPath) && await File.ReadAllTextAsync(FullPath, cancellationToken).ConfigureAwait(false) is { Length: > 0 } id)
                return id;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw DockerException.FailedTo(operation, $"the id of the image cannot be read: {exception.Message}", exception);
        }

        throw DockerException.FailedTo(operation, "the docker command ended without the id of the image.");
    }

    /// <summary>Deletes the file. If somebody holds it, for example a virus scanner, only the log learns of it: the outcome of the
    /// build matters more.</summary>
    public void Dispose()
    {
        try
        {
            _directory.Delete(recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log($"The temporary directory '{_directory.FullName}' could not be deleted: {exception.Message}");
        }
    }

    // Only this user may write there: docker creates the file anew when the build is done.
    private static DirectoryInfo CreateDirectory(string operation)
    {
        try
        {
            return Directory.CreateTempSubdirectory();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw DockerException.FailedTo(operation, $"a temporary directory cannot be created: {exception.Message}", exception);
        }
    }
}
