namespace NetDock.Files;

/// <summary>Finds everything in a directory of this machine. A link counts as what it leads to.</summary>
internal static class HostTree
{
    /// <returns>Every file and directory with its path from the given one, such as <c>conf.d/web.conf</c>. A directory comes before
    /// what is in it.</returns>
    /// <exception cref="IOException">A link leads to a directory that contains it.</exception>
    public static IEnumerable<(string Name, FileSystemInfo Info)> Enumerate(DirectoryInfo directory) => Enumerate(directory, "", []);

    private static IEnumerable<(string Name, FileSystemInfo Info)> Enumerate(
        DirectoryInfo directory, string prefix, IReadOnlyList<string> above)
    {
        var path = (directory.ResolveLinkTarget(returnFinalTarget: true) ?? directory).FullName;
        if (above.Contains(path))
            throw new IOException($"The link '{directory.FullName}' leads to '{path}', which contains the link.");

        foreach (var child in directory.EnumerateFileSystemInfos())
        {
            var name = prefix + child.Name;
            yield return (name, child);
            if (child is DirectoryInfo subdirectory)
                foreach (var item in Enumerate(subdirectory, $"{name}/", [.. above, path]))
                    yield return item;
        }
    }
}
