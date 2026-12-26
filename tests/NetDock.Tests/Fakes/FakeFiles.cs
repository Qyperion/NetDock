using NetDock.Containers;

using System.Formats.Tar;
using System.Net;
using System.Text;

namespace NetDock.Tests.Fakes;

/// <summary>The files of a container on a fake engine. There is only what a test adds, and the root directory.</summary>
internal sealed class FakeFiles
{
    private const string Archive = "containers/c1/archive";
    private const uint Permissions = 0b111_101_101;

    private readonly Dictionary<string, (uint Mode, string LinkTarget)> _paths = [];

    /// <param name="options">Null for the defaults.</param>
    /// <param name="tmpfs">The JSON of the tmpfs mounts, as in <see cref="FakeEngineHandler.Inspection"/>.</param>
    /// <param name="mounts">The JSON of the other mounts.</param>
    public FakeFiles(DockerEngineOptions? options = null, string tmpfs = "null", string mounts = "[]")
    {
        Container = new DockerContainer(Engine.CreateEngine(options), "c1", "db");
        AddDirectory("/");
        Engine
            .Answer(HttpMethod.Get, "containers/c1/json", HttpStatusCode.OK, FakeEngineHandler.Inspection(tmpfs: tmpfs, mounts: mounts))
            .Answer(HttpMethod.Head, Archive, (request, _) => Task.FromResult(Stat(PathOf(request))))
            .Answer(HttpMethod.Get, Archive, async (_, cancellationToken) =>
            {
                await Task.Delay(DownloadDelay, cancellationToken);
                return FakeEngineHandler.CreateResponse(Download, "application/x-tar");
            });
    }

    public FakeEngineHandler Engine { get; } = new();

    public DockerContainer Container { get; }

    /// <summary>What the engine sends when it is asked for a file or a directory.</summary>
    public PieceStream Download { get; set; } = new();

    /// <summary>How long the engine needs to begin with that.</summary>
    public TimeSpan DownloadDelay { get; set; }

    /// <summary>Whether the engine finds nothing at all in the container.</summary>
    public bool IsOutOfReach { get; init; }

    /// <summary>Method and path of the requests so far, but not of the first one, which asks for the mounts.</summary>
    public IEnumerable<string> Requests =>
        Engine.Requests.Skip(1).Select(r => Uri.UnescapeDataString($"{r}").Replace($"{Archive}?path=", ""));

    public FakeFiles AddDirectory(string path) => Add(path, 1u << 31);

    public FakeFiles AddFile(string path) => Add(path, 0);

    /// <param name="path">Where the link is.</param>
    /// <param name="target">Where it leads in the end. The engine follows the links on the way itself.</param>
    public FakeFiles AddLink(string path, string target) => Add(path, 1 << 27, target);

    /// <param name="path">Where it is.</param>
    /// <param name="kind">The bits of its kind in <c>os.FileMode</c> of Go.</param>
    /// <param name="linkTarget">Only for a link.</param>
    public FakeFiles Add(string path, uint kind, string linkTarget = "")
    {
        _paths.Add(path, (kind | Permissions, linkTarget));
        return this;
    }

    /// <summary>Accepts uploads.</summary>
    public FakeFiles AcceptUploads()
    {
        Engine.Answer(HttpMethod.Put, Archive, HttpStatusCode.OK);
        return this;
    }

    /// <summary>Sets <see cref="Download"/> to an archive with these entries.</summary>
    public FakeFiles AnswerWith(params PaxTarEntry[] entries)
    {
        Download = new PieceStream(ArchiveOf(entries));
        return this;
    }

    public static byte[] ArchiveOf(params PaxTarEntry[] entries)
    {
        var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
            foreach (var entry in entries)
                writer.WriteEntry(entry);

        return archive.ToArray();
    }

    /// <summary>The entries of the only upload.</summary>
    public IReadOnlyList<TarEntry> ReadUpload()
    {
        var upload = Assert.Single(Engine.Requests, r => r.Method == HttpMethod.Put);
        using var reader = new TarReader(new MemoryStream(upload.Bytes!));
        var entries = new List<TarEntry>();
        while (reader.GetNextEntry(copyData: true) is { } entry)
            entries.Add(entry);

        return entries;
    }

    public static PaxTarEntry Directory(string name) => new(TarEntryType.Directory, name);

    public static PaxTarEntry File(string name, string content = "", UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite) =>
        new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)), Mode = mode };

    public static PaxTarEntry Link(TarEntryType type, string name, string target) => new(type, name) { LinkName = target };

    /// <summary>The content of a file in an archive.</summary>
    public static string TextOf(TarEntry entry) => entry.DataStream is null ? "" : new StreamReader(entry.DataStream).ReadToEnd();

    private static string PathOf(RecordedRequest request) => Uri.UnescapeDataString(request.Query["?path=".Length..]);

    private HttpResponseMessage Stat(string path)
    {
        if (IsOutOfReach || !_paths.TryGetValue(path, out var stat))
            return FakeEngineHandler.CreateResponse(HttpStatusCode.NotFound);

        var json = $$"""{"name":"x","size":1,"mode":{{stat.Mode}},"mtime":"2026-05-01T10:00:00Z","linkTarget":"{{stat.LinkTarget}}"}""";
        var answer = FakeEngineHandler.CreateResponse(HttpStatusCode.OK);
        answer.Headers.Add("X-Docker-Container-Path-Stat", Convert.ToBase64String(Encoding.UTF8.GetBytes(json)));
        return answer;
    }
}
