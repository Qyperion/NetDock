using System.Formats.Tar;

namespace NetDock.Files;

/// <summary>Writes a file or a directory of a container to this machine, and nothing outside of the given path.</summary>
/// <param name="root">The full path of the file or directory, without a separator at the end.</param>
/// <param name="leaveOut">Learns what is neither a file nor a directory: its path from the root and its kind.</param>
internal sealed class ArchiveExtractor(string root, Action<string, TarEntryType> leaveOut)
{
    // Windows and macOS take two names that differ only in case for one, so the second file would replace the first.
    private readonly HashSet<string> _written = new(
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    // Those that exist by now, with no link among them.
    private readonly HashSet<string> _directories = [];

    /// <param name="entry">The next entry. The first part of its name is that of the file or directory itself.</param>
    /// <param name="cancellationToken">Stops the writing of a file.</param>
    /// <exception cref="IOException">This system does not allow the name, or something else is in its place.</exception>
    public async Task ExtractAsync(TarEntry entry, CancellationToken cancellationToken)
    {
        var name = GetName(entry.Name);
        var isSecondName = entry.EntryType == TarEntryType.HardLink && _written.Contains(ToKey(GetName(entry.LinkName)));
        if (!isSecondName && entry.EntryType is not (TarEntryType.Directory or TarEntryType.RegularFile))
        {
            leaveOut(name, entry.EntryType);
            return;
        }

        if (!_written.Add(ToKey(name)))
            throw new IOException($"This system takes '{name}' and another name for one, because they differ only in case or in the form of an accent.");

        var path = GetPath(name);
        switch (entry.EntryType)
        {
            case TarEntryType.Directory:
                CreateDirectory(path);
                break;
            case TarEntryType.RegularFile when Directory.Exists(path):
                throw new IOException($"'{path}' is a directory, and the path has to name the file itself.");
            case TarEntryType.RegularFile:
                CreateDirectory(Path.GetDirectoryName(path));
                await entry.ExtractToFileAsync(path, overwrite: true, cancellationToken).ConfigureAwait(false);
                break;
            default:
                CreateDirectory(Path.GetDirectoryName(path));
                // The archive has the content of a file with two names only once. Overwriting would follow a link in its place.
                File.Delete(path);
                File.Copy(GetPath(GetName(entry.LinkName)), path);
                break;
        }
    }

    // Together with those on the way to it. The engine names every directory before what is in it, but a link that is there already
    // must not lead a file away even if one is missing in the archive. Only the root itself may be a link. The root of a drive is in no
    // directory.
    private void CreateDirectory(string? path)
    {
        var fromTheTop = new Stack<string>();
        for (; path is not null && _directories.Add(path); path = path.Length > root.Length ? Path.GetDirectoryName(path) : null)
            fromTheTop.Push(path);

        foreach (var directory in fromTheTop)
        {
            if (Directory.CreateDirectory(directory).LinkTarget is not null && directory.Length > root.Length)
                throw new IOException($"'{directory}' is a link, which may lead out of '{root}'.");
        }
    }

    // For macOS a letter with an accent is also the same as the letter and the accent after it.
    private static string ToKey(string name) => OperatingSystem.IsMacOS() ? name.Normalize() : name;

    private static string GetName(string entryName)
    {
        var name = entryName.TrimEnd('/');
        return name.Contains('/') ? name[(name.IndexOf('/') + 1)..] : "";
    }

    private string GetPath(string name)
    {
        // .NET puts it in place of what is no UTF-8, so the file would get another name.
        if (name.Contains('\uFFFD'))
            throw new IOException($"The name '{name}' is not in UTF-8.");

        // Windows would drop a dot or a space at the end of a name, or write to a device or to a stream of another file.
        var path = Path.Join(root, name.Replace('/', Path.DirectorySeparatorChar));
        var given = name == "" ? Path.GetFileName(root) : name;
        var isPossible = Path.GetFullPath(path) == path && given.Split('/').All(n => n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
        return isPossible ? path : throw new IOException($"This system allows no file with the name '{given}'.");
    }
}
