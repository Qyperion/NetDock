namespace NetDock.Files;

/// <summary>A file or a directory on its way into a container.</summary>
/// <param name="Path">The absolute path in the container, without links in it.</param>
/// <param name="Mode">The permissions in the container.</param>
/// <param name="ModifiedAt">The time of the last change.</param>
/// <param name="Open">Opens the content of a file. Null for a directory.</param>
internal sealed record UploadItem(string Path, UnixFileMode Mode, DateTimeOffset ModifiedAt, Func<Stream>? Open)
{
    /// <summary>0644: everybody may read, and the owner may write.</summary>
    public const UnixFileMode Readable =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    /// <summary>0755: everybody may also run a file or enter a directory.</summary>
    public const UnixFileMode Executable =
        Readable | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <param name="source">A file or directory of this machine, or a link to one.</param>
    /// <param name="path">See <see cref="Path"/>.</param>
    public static UploadItem From(FileSystemInfo source, string path) => new(
        path,
        // Windows does not know which files are scripts.
        OperatingSystem.IsWindows() ? Executable : source.UnixFileMode,
        source.LastWriteTimeUtc,
        source is DirectoryInfo ? null : () => OpenFile(source.FullName));

    // Somebody else may be writing to it, for example to a log.
    private static FileStream OpenFile(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}
