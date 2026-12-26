using NetDock.Cli;
using NetDock.Engine;

namespace NetDock.Tests.Fakes;

/// <summary>A program in place of the <c>docker</c> command, with a directory in which it leaves what it was started with and
/// finds what to do. The last argument of every command has to be this directory.</summary>
/// <param name="directoryName">By default a name with a space, which a command line easily breaks.</param>
internal sealed class FakeDocker(string directoryName = "the context") : IDisposable
{
    public static readonly EngineEndpoint Endpoint = new(new Uri("unix:///var/run/docker.sock"), "a test");

    private const string Program = "NetDock.FakeDocker";

    public string DirectoryPath { get; } =
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "fake-docker", Guid.NewGuid().ToString("N"), directoryName)).FullName;

    /// <summary>What the program was started with, once for each start.</summary>
    public IReadOnlyList<FakeDockerCall> Calls =>
    [
        .. Directory.GetFiles(DirectoryPath, "*.arguments").Select(f => new FakeDockerCall(
            File.ReadAllText(f).Split('\0'),
            File.ReadAllText(Path.ChangeExtension(f, ".environment")).Split('\0').Select(v => v.Split('=', 2)).ToDictionary(v => v[0], v => v[1]))),
    ];

    /// <summary>What the <c>docker</c> command is called in a directory of <c>PATH</c>.</summary>
    public static string CommandName => OperatingSystem.IsWindows() ? "docker.exe" : "docker";

    /// <summary>Puts the program into a directory under the name of the command.</summary>
    public static void InstallTo(string directory)
    {
        var program = new FileInfo(ProgramPath());
        foreach (var file in program.Directory!.GetFiles())
            file.CopyTo(Path.Combine(directory, file.Name == program.Name ? CommandName : file.Name));
    }

    public DockerCli CreateCli(DockerEngineOptions? options = null, EngineEndpoint? endpoint = null) =>
        new(options ?? new DockerEngineOptions(), endpoint ?? Endpoint, ProgramPath());

    /// <summary>A command that waits only so long for the output that a process which it left behind holds open.</summary>
    public DockerCli CreateCli(TimeSpan outputTimeout) => new(new DockerEngineOptions(), Endpoint, ProgramPath()) { OutputTimeout = outputTimeout };

    /// <param name="handler">What answers the requests. Null for an engine that gets none.</param>
    public DockerEngine CreateEngine(DockerEngineOptions? options = null, FakeEngineHandler? handler = null, TimeProvider? clock = null)
    {
        options ??= new DockerEngineOptions();
        return new DockerEngine((handler ?? new FakeEngineHandler()).CreateClient(options), CreateCli(options), options, Endpoint)
        {
            Clock = clock ?? TimeProvider.System,
        };
    }

    /// <summary>Tells the program what to do: see the start of its source.</summary>
    public FakeDocker With(string fileName, string content = "")
    {
        File.WriteAllText(Path.Combine(DirectoryPath, fileName), content);
        return this;
    }

    /// <summary>Lets the processes end that <c>hang</c> asked for.</summary>
    public void StopHanging() => File.Delete(Path.Combine(DirectoryPath, "hang"));

    /// <summary>Waits until the processes run that <c>hang</c>, <c>leave</c> or <c>orphan</c> asks for.</summary>
    public Task WaitForItsProcessesAsync()
    {
        return Eventually.IsTrueAsync("the program and its child run", () => Has("child.lock") && (Has("parent.lock") || !Has("hang")));

        bool Has(string fileName) => File.Exists(Path.Combine(DirectoryPath, fileName));
    }

    public void Dispose() => Directory.GetParent(DirectoryPath)!.Delete(recursive: true);

    // The output of this project is in bin/<configuration>/<framework>, and so is that of the program.
    private static string ProgramPath()
    {
        var framework = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        var file = OperatingSystem.IsWindows() ? $"{Program}.exe" : Program;
        var path = Path.Combine(Repository.Root, "tests", Program, "bin", framework.Parent!.Name, framework.Name, file);
        Assert.True(File.Exists(path), $"Build the whole solution first: '{path}' does not exist.");
        return path;
    }
}
