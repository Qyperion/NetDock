using NetDock.Files;

using System.Net;
using System.Text;

namespace NetDock.Containers;

public sealed partial class DockerContainer
{
    /// <summary>Copies a file or a directory of this machine into the container, whether it runs, has stopped or was never
    /// started.</summary>
    /// <remarks>
    /// <para>Both paths name the file or the directory itself, with or without a slash at the end, and never the directory into which
    /// it goes. Missing directories are created, and an existing file is replaced. An existing directory keeps its owner, its
    /// permissions and its other files.</para>
    /// <para>What is new in the container belongs to the root user. From Linux and macOS it keeps its permissions. Windows has no
    /// such permissions, so from there everybody may read and run it (0755).</para>
    /// <para>There is no time limit. A cancelled or failed copy can leave a part behind. As long as the copy goes on, the engine
    /// answers no other request about this container.</para>
    /// </remarks>
    /// <param name="hostPath">An existing file or directory. A relative path starts at the current directory. A link stands for what
    /// it leads to, also inside the directory. A pipe there holds up the copy until somebody writes to it, and then the copy
    /// fails.</param>
    /// <param name="containerPath">An absolute path. Links on the way and at its end are followed.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <exception cref="ArgumentException"><paramref name="hostPath"/> does not exist, or <paramref name="containerPath"/> does not
    /// begin with a slash or has <c>.</c> or <c>..</c> in it.</exception>
    /// <exception cref="DockerException">
    /// <para>There is a directory in place of a file, or the other way round, a link leads to a directory that contains it, or a file
    /// cannot be read or changes its length meanwhile.</para>
    /// <para>Files would be lost, because they go to where only processes of the container see them (<c>/dev</c>, <c>/proc</c>,
    /// <c>/sys</c> and <see cref="ContainerOptions.Tmpfs"/>), or in place of one that Docker makes at every start
    /// (<c>/etc/hosts</c>, <c>/etc/hostname</c> and <c>/etc/resolv.conf</c>).</para>
    /// <para>The engine refused, for example because the file system is read-only, or did not answer.</para>
    /// </exception>
    public async Task CopyToAsync(string hostPath, string containerPath, CancellationToken cancellationToken = default)
    {
        var source = GetFullPath(hostPath);
        ThrowIfNotAbsolute(containerPath);
        if (!Path.Exists(source))
            throw new ArgumentException($"'{source}' does not exist.", nameof(hostPath));

        var operation = $"copy '{source}' to '{containerPath}' in container {_label}";
        var files = await OpenFilesAsync(operation, cancellationToken).ConfigureAwait(false);
        var isDirectory = Directory.Exists(source);
        var target = await files.FindTargetAsync(containerPath, isDirectory, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<UploadItem> items;
        try
        {
            items = isDirectory
                ? await files.ListAsync(new DirectoryInfo(source), target, cancellationToken).ConfigureAwait(false)
                : [UploadItem.From(new FileInfo(source), target.Path)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw DockerException.FailedTo(operation, exception.Message, exception);
        }

        await files.UploadAsync(target.Directory, items, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Copies a file or a directory of the container to this machine, whether the container runs, has stopped or was never
    /// started.</summary>
    /// <remarks>
    /// <para>Both paths name the file or the directory itself, with or without a slash at the end, and never the directory into which
    /// it goes. Missing directories are created, and an existing file is replaced. An existing directory keeps its other
    /// files.</para>
    /// <para>Links, devices, pipes and sockets inside a directory are left out. <see cref="DockerEngineOptions.Log"/> names them, but
    /// not the sockets, about which the engine says nothing. On Linux and macOS files keep their permissions as far as the umask
    /// allows, but not setuid and setgid.</para>
    /// <para>There is no time limit. A cancelled or failed copy can leave a part behind. As long as the copy goes on, the engine
    /// answers no other request about this container.</para>
    /// </remarks>
    /// <param name="containerPath">The absolute path of an existing file or directory. Links on the way and at its end are
    /// followed.</param>
    /// <param name="hostPath">Where to put it. A relative path starts at the current directory. Nothing is written outside of it, not
    /// even through a link in it.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <exception cref="ArgumentException"><paramref name="containerPath"/> does not begin with a slash or has <c>.</c> or <c>..</c>
    /// in it, or <paramref name="hostPath"/> is empty.</exception>
    /// <exception cref="DockerException">
    /// <para>There is nothing at <paramref name="containerPath"/> (<see cref="HttpStatusCode.NotFound"/>), or only processes of the
    /// container see it or a part of it: <c>/dev</c>, <c>/proc</c>, <c>/sys</c> and <see cref="ContainerOptions.Tmpfs"/>.</para>
    /// <para>A file cannot be written. For example there is a directory in its place, Windows does not allow its name, or two names
    /// differ only in case, which are one name on Windows and macOS.</para>
    /// <para>The engine refused or did not answer, or the connection broke.</para>
    /// </exception>
    public async Task CopyFromAsync(string containerPath, string hostPath, CancellationToken cancellationToken = default)
    {
        ThrowIfNotAbsolute(containerPath);
        var target = GetFullPath(hostPath);
        var files = await OpenFilesAsync($"copy '{containerPath}' of container {_label} to '{target}'", cancellationToken).ConfigureAwait(false);
        var source = await files.FindSourceAsync(containerPath, cancellationToken).ConfigureAwait(false);
        var extractor = new ArchiveExtractor(target, (name, type) => _engine.Options.Log?.Invoke(
            $"'{containerPath.TrimEnd('/')}/{name}' of container {_label} was not copied, because it is a {type}."));
        await files.DownloadAsync(source.Path, e => extractor.ExtractAsync(e, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes a file in the container, whether it runs, has stopped or was never started.</summary>
    /// <remarks>Missing directories are created, and an existing file is replaced. The file belongs to the root user. A cancelled or
    /// failed call can leave a part of it.</remarks>
    /// <param name="containerPath">The absolute path of the file. Links on the way and at its end are followed.</param>
    /// <param name="content">The whole content.</param>
    /// <param name="mode">The permissions. Null for 0644: everybody may read the file, and the root user may write it.</param>
    /// <param name="cancellationToken">Cancels the writing.</param>
    /// <exception cref="ArgumentException"><paramref name="containerPath"/> does not begin with a slash or has <c>.</c> or <c>..</c>
    /// in it.</exception>
    /// <exception cref="DockerException">
    /// <para><paramref name="containerPath"/> is a directory.</para>
    /// <para>The file would be lost, because it goes to where only processes of the container see it (<c>/dev</c>, <c>/proc</c>,
    /// <c>/sys</c> and <see cref="ContainerOptions.Tmpfs"/>), or in place of one that Docker makes at every start
    /// (<c>/etc/hosts</c>, <c>/etc/hostname</c> and <c>/etc/resolv.conf</c>).</para>
    /// <para>The engine refused, for example because the file system is read-only, or did not answer.</para>
    /// </exception>
    public async Task WriteFileAsync(
        string containerPath, ReadOnlyMemory<byte> content, UnixFileMode? mode = null, CancellationToken cancellationToken = default)
    {
        ThrowIfNotAbsolute(containerPath);
        var files = await OpenFilesAsync($"write '{containerPath}' in container {_label}", cancellationToken).ConfigureAwait(false);
        var target = await files.FindTargetAsync(containerPath, isDirectory: false, cancellationToken).ConfigureAwait(false);
        var item = new UploadItem(target.Path, mode ?? UploadItem.Readable, DateTimeOffset.UtcNow, () => new MemoryStream(content.ToArray()));
        await files.UploadAsync(target.Directory, [item], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes a text file in the container, whether it runs, has stopped or was never started.</summary>
    /// <param name="containerPath">The absolute path of the file. Links on the way and at its end are followed.</param>
    /// <param name="content">The whole text. It is written as UTF-8 without a byte order mark.</param>
    /// <param name="mode">The permissions. Null for 0644: everybody may read the file, and the root user may write it.</param>
    /// <param name="cancellationToken">Cancels the writing.</param>
    /// <inheritdoc cref="WriteFileAsync(string, ReadOnlyMemory{byte}, UnixFileMode?, CancellationToken)"/>
    public async Task WriteFileAsync(
        string containerPath, string content, UnixFileMode? mode = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        await WriteFileAsync(containerPath, Encoding.UTF8.GetBytes(content), mode, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a file of the container, whether the container runs, has stopped or was never started.</summary>
    /// <remarks>The content is kept in memory. For a large file <see cref="CopyFromAsync"/> is better.</remarks>
    /// <param name="containerPath">The absolute path of the file. Links on the way and at its end are followed.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="ArgumentException"><paramref name="containerPath"/> does not begin with a slash or has <c>.</c> or <c>..</c>
    /// in it.</exception>
    /// <exception cref="DockerException">There is nothing at <paramref name="containerPath"/>
    /// (<see cref="HttpStatusCode.NotFound"/>), it is a directory, or only processes of the container see it: <c>/dev</c>,
    /// <c>/proc</c>, <c>/sys</c> and <see cref="ContainerOptions.Tmpfs"/>. Or the engine refused or did not answer, or the connection
    /// broke.</exception>
    public async Task<byte[]> ReadFileAsync(string containerPath, CancellationToken cancellationToken = default)
    {
        ThrowIfNotAbsolute(containerPath);
        var operation = $"read '{containerPath}' in container {_label}";
        var files = await OpenFilesAsync(operation, cancellationToken).ConfigureAwait(false);
        var source = await files.FindSourceAsync(containerPath, cancellationToken).ConfigureAwait(false);
        if (source.Stat!.IsDirectory)
            throw DockerException.FailedTo(operation, $"'{source.Path}' is a directory.");

        var content = new MemoryStream();
        await files.DownloadAsync(
            source.Path,
            e => e.DataStream?.CopyToAsync(content, cancellationToken) ?? Task.CompletedTask,
            cancellationToken).ConfigureAwait(false);
        return content.ToArray();
    }

    private async Task<ContainerFiles> OpenFilesAsync(string operation, CancellationToken cancellationToken)
    {
        var inspection = await InspectAsync(cancellationToken).ConfigureAwait(false);
        return await ContainerFiles.OpenAsync(_engine.Client, inspection, operation, cancellationToken).ConfigureAwait(false);
    }

    private static string GetFullPath(string hostPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPath);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(hostPath));
    }

    private static void ThrowIfNotAbsolute(string containerPath)
    {
        ArgumentNullException.ThrowIfNull(containerPath);
        if (!containerPath.StartsWith('/') || containerPath.Split('/').Any(n => n is "." or ".."))
            throw new ArgumentException(
                $"'{containerPath}' is no absolute path in a container: such a path begins with a slash and has no '.' or '..' in it.",
                nameof(containerPath));
    }
}
