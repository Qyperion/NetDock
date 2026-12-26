using System.Formats.Tar;
using System.Net;

namespace NetDock.Files;

/// <summary>An archive that is made while it is sent, so no file has to fit into memory.</summary>
/// <param name="directory">The directory in the container to which the engine extracts it. All items are below.</param>
/// <param name="items">What is in it.</param>
/// <param name="operation">See <see cref="Engine.EngineRequest.Operation"/>.</param>
internal sealed class TarContent(string directory, IReadOnlyList<UploadItem> items, string operation) : HttpContent
{
    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    /// <exception cref="DockerException">A file of this machine cannot be read. An <see cref="IOException"/> would pass for a
    /// failure of the connection.</exception>
    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true);
        try
        {
            foreach (var item in items)
                await WriteAsync(writer, item, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw DockerException.FailedTo(operation, exception.Message, exception);
        }

        // Writes the end of the archive, which an incomplete one must not have.
        await writer.DisposeAsync().ConfigureAwait(false);
    }

    private async Task WriteAsync(TarWriter writer, UploadItem item, CancellationToken cancellationToken)
    {
        // On another thread: opening a pipe waits until somebody writes to it, and the system does not know the token.
        using var content = item.Open is null
            ? null
            : await Task.Run(item.Open, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        if (content?.CanSeek == false)
            throw new IOException($"The source of '{item.Path}' is a pipe or a device, and not a file.");

        var type = content is null ? TarEntryType.Directory : TarEntryType.RegularFile;
        var entry = new PaxTarEntry(type, item.Path[(directory.Length + 1)..]) { Mode = item.Mode, ModificationTime = item.ModifiedAt };
        if (content is not null)
            entry.DataStream = content;

        // TarWriter does not notice when a file is shorter in the end than its header says. The next one would become a part of it.
        var length = content?.Length;
        await writer.WriteEntryAsync(entry, cancellationToken).ConfigureAwait(false);
        if (content?.Position != length)
            throw new IOException($"The file for '{item.Path}' changed its length while it was copied.");
    }
}
