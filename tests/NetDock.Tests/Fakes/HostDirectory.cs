namespace NetDock.Tests.Fakes;

/// <summary>A temporary directory of this machine. Its paths are given with slashes on every system.</summary>
internal sealed class HostDirectory : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("files of a test ");

    public string At(string path) => Path.Combine(_root.FullName, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Writes a file and creates the directories on the way to it.</summary>
    /// <returns>Its full path.</returns>
    public string Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllText(At(path), content);
        return At(path);
    }

    /// <summary>The paths of everything in one of its directories.</summary>
    public IEnumerable<string> List(string directory) => new DirectoryInfo(At(directory))
        .EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
        .Select(i => Path.GetRelativePath(At(directory), i.FullName).Replace(Path.DirectorySeparatorChar, '/'))
        .Order(StringComparer.Ordinal);

    public void Dispose() => _root.Delete(recursive: true);
}
