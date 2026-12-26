namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>A directory with the files of an image, for example <c>new BuildContext { ["Dockerfile"] = "FROM scratch" }</c>. Its
/// path has a space and ends with a separator: a command line easily breaks both.</summary>
internal sealed class BuildContext : IDisposable
{
    /// <summary>The start of a Dockerfile whose image downloads nothing and is removed at the end of the run.</summary>
    public static readonly string FromScratch = $"FROM scratch\nLABEL {TestRun.Label}\n";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("build-");

    public BuildContext() => DirectoryPath = _root.CreateSubdirectory("the context").FullName + Path.DirectorySeparatorChar;

    public string DirectoryPath { get; }

    public string this[string file]
    {
        set
        {
            var path = Path.Combine(DirectoryPath, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, value);
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
