using NetDock.Containers;
using NetDock.Engine;

using System.Formats.Tar;
using System.Net;
using System.Text.Json;

namespace NetDock.Files;

/// <summary>The files of a container for one operation, as the engine reaches them: from outside, so the container need not
/// run.</summary>
/// <remarks>While the engine sends or receives files, every other request about the same container waits.</remarks>
/// <param name="client">Sends the requests.</param>
/// <param name="containerId">The full id.</param>
/// <param name="operation">See <see cref="EngineRequest.Operation"/>.</param>
internal sealed class ContainerFiles(EngineClient client, string containerId, string operation)
{
    // Docker mounts its own files there at every start, so nobody would ever read others.
    private static readonly string[] MadeByDocker = ["/etc/hosts", "/etc/hostname", "/etc/resolv.conf"];

    // The engine sees mounts from the disk. In place of one in memory it sees the directory below: it puts files there that no
    // process of the container finds, and reports success.
    private readonly List<string> _inMemory = ["/dev", "/proc", "/sys"];
    private readonly List<string> _onDisk = [];

    public static async Task<ContainerFiles> OpenAsync(
        EngineClient client, ContainerInspection container, string operation, CancellationToken cancellationToken)
    {
        var files = new ContainerFiles(client, container.Id, operation);
        var mounts = (container.Mounts ?? []).ToLookup(m => m.Type == "tmpfs", m => m.Destination);
        // In most images /var/run is a link, and then the real mount is on /run. The outer ones first: they hide the links below.
        foreach (var path in mounts[true].Concat(container.HostConfig.Tmpfs?.Keys ?? []).OrderBy(p => p.Length))
            files._inMemory.Add((await files.FollowLinksAsync(path, cancellationToken).ConfigureAwait(false)).Path);

        foreach (var path in mounts[false])
            files._onDisk.Add((await files.FollowLinksAsync(path, cancellationToken).ConfigureAwait(false)).Path);

        return files;
    }

    /// <summary>Finds where a file or a directory has to go.</summary>
    /// <exception cref="DockerException">There is a directory in place of the file, or the other way round.</exception>
    public async Task<ContainerPath> FindTargetAsync(string path, bool isDirectory, CancellationToken cancellationToken)
    {
        var target = await FindAsync(path, cancellationToken).ConfigureAwait(false);
        if (target.Stat is null || target.Stat.IsDirectory == isDirectory)
            return target;

        throw isDirectory ? NoDirectory(path) : Failure($"'{path}' is a directory, and the path has to name the file itself.");
    }

    /// <summary>Finds a file or a directory to read.</summary>
    /// <exception cref="DockerException">There is none, or the engine does not see all of it.</exception>
    public async Task<ContainerPath> FindSourceAsync(string path, CancellationToken cancellationToken)
    {
        var source = await FindAsync(path, cancellationToken).ConfigureAwait(false);
        if (_inMemory.FirstOrDefault(m => IsWithin(m, source.Path)) is { } mount)
            throw InMemory(mount);

        return source.Stat switch
        {
            null => throw DockerException.FailedTo(operation, $"'{source.Path}' does not exist.", status: HttpStatusCode.NotFound),
            { IsDirectory: false, IsFile: false } => throw Failure($"'{source.Path}' is neither a file nor a directory."),
            _ => source,
        };
    }

    /// <summary>Lists what has to be sent so that the container gets a directory of this machine.</summary>
    /// <returns>All files, and the directories that the container does not have. An entry for one that exists would give it another
    /// owner and other permissions.</returns>
    public async Task<IReadOnlyList<UploadItem>> ListAsync(DirectoryInfo source, ContainerPath target, CancellationToken cancellationToken)
    {
        var items = new List<UploadItem>();
        var existing = new HashSet<string>();
        if (target.Stat is null)
            items.Add(UploadItem.From(source, target.Path));
        else
            existing.Add(target.Path);

        foreach (var (name, info) in HostTree.Enumerate(source))
        {
            var path = $"{target.Path}/{name}";
            var mayExist = info is DirectoryInfo && existing.Contains(path[..path.LastIndexOf('/')]);
            if (!mayExist || await StatAsync(path, cancellationToken).ConfigureAwait(false) is not { } stat)
                items.Add(UploadItem.From(info, path));
            else if (stat.IsDirectory)
                existing.Add(path);
            else if (stat.LinkTarget.Length > 0)
                throw Failure($"'{path}' is a link to '{stat.LinkTarget}'. Copy '{info.FullName}' on its own, to '{path}'.");
            else
                throw NoDirectory(path);
        }

        return items;
    }

    /// <summary>Puts files and directories into the container, together with missing directories on the way to them.</summary>
    /// <param name="directory">An existing directory. All items are below.</param>
    /// <param name="items">What to put there.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task UploadAsync(string directory, IReadOnlyList<UploadItem> items, CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            if (FindInMemory(item.Path) is { } mount)
                throw InMemory(mount);

            if (MadeByDocker.Contains(item.Path))
                throw Failure(
                    $"Docker makes '{item.Path}' anew at every start. ContainerOptions.ConfigureRequest can set ExtraHosts, Hostname and Dns.");
        }

        // Without the parameter the engine would put a file in place of a directory, and the other way round.
        var request = new EngineRequest(HttpMethod.Put, $"{Archive($"{directory}/")}&noOverwriteDirNonDir=true", operation)
        {
            Content = new TarContent(directory, items, operation),
            ExtraTime = Timeout.InfiniteTimeSpan,
        };
        await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a file or a directory.</summary>
    /// <param name="path">Its path, without links in it.</param>
    /// <param name="readAsync">Gets the entries of its archive one after the other. The first one is the file or directory
    /// itself.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task DownloadAsync(string path, Func<TarEntry, Task> readAsync, CancellationToken cancellationToken)
    {
        var request = new EngineRequest(HttpMethod.Get, Archive(path), operation) { ExtraTime = Timeout.InfiniteTimeSpan };
        using var answer = await client.OpenAsync(request, cancellationToken).ConfigureAwait(false);
        using var archive = new TarReader(await answer.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
        var name = path;
        try
        {
            while (await archive.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false) is { } entry)
            {
                name = entry.Name;
                await readAsync(entry).ConfigureAwait(false);
            }
        }
        catch (EndOfStreamException exception)
        {
            throw DockerException.FailedTo(
                operation,
                $"what the engine sent ends too early, after the beginning of '{name}'. Perhaps a file became shorter while it was read.",
                exception);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw DockerException.FailedTo(operation, exception.Message, exception);
        }
    }

    private async Task<ContainerPath> FindAsync(string path, CancellationToken cancellationToken)
    {
        var found = await FollowLinksAsync(path, cancellationToken).ConfigureAwait(false);
        return FindInMemory(found.Path) is { } mount ? throw InMemory(mount) : found;
    }

    // As a process of the container would. The engine tells only whether the last part of a path is a link.
    private async Task<ContainerPath> FollowLinksAsync(string path, CancellationToken cancellationToken)
    {
        var names = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var directory = "";
        for (var i = 0; i < names.Length; i++)
        {
            var found = $"{directory}/{names[i]}";
            // What the engine sees there is hidden from the processes, also a link.
            if (FindInMemory(found) is not null)
            {
                directory = found;
                continue;
            }

            switch (await StatAsync(found, cancellationToken).ConfigureAwait(false))
            {
                case null when directory == "" && await StatAsync("/", cancellationToken).ConfigureAwait(false) is null:
                    throw Failure("the engine cannot open the file system of the container. The source of a bind mount may be gone.");
                case null:
                    return new ContainerPath(string.Join('/', [directory, .. names[i..]]), null, directory);
                case { LinkTarget: { Length: > 0 } target }:
                    return await FollowLinksAsync(string.Join('/', [target, .. names[(i + 1)..]]), cancellationToken).ConfigureAwait(false);
                case { IsDirectory: true }:
                    directory = found;
                    break;
                case var stat:
                    return i == names.Length - 1 ? new ContainerPath(found, stat, directory) : throw NoDirectory(found);
            }
        }

        return new ContainerPath(directory, PathStat.Directory, directory);
    }

    private async Task<PathStat?> StatAsync(string path, CancellationToken cancellationToken)
    {
        var request = new EngineRequest(HttpMethod.Head, Archive(path), operation) { AlsoAccepted = [HttpStatusCode.NotFound] };
        try
        {
            using var answer = await client.OpenAsync(request, cancellationToken).ConfigureAwait(false);
            return answer.StatusCode == HttpStatusCode.NotFound ? null : ReadStat(answer);
        }
        catch (DockerException exception) when (exception.StatusCode >= HttpStatusCode.BadRequest)
        {
            // An answer to HEAD has no body, in which the engine could tell the reason.
            throw DockerException.FailedTo(
                operation,
                $"the engine cannot look for '{path}' and gives no reason. A link may lead to itself, or a name may be too long.",
                exception,
                exception.StatusCode);
        }
    }

    private PathStat? ReadStat(HttpResponseMessage answer)
    {
        try
        {
            var stat = answer.Headers.GetValues("X-Docker-Container-Path-Stat").Single();
            return JsonSerializer.Deserialize(Convert.FromBase64String(stat), FileJsonContext.Default.PathStat);
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or JsonException)
        {
            throw DockerException.FailedTo(operation, $"unexpected answer. {exception.Message}", exception, answer.StatusCode);
        }
    }

    // The innermost mount counts: a volume inside of a mount in memory is on the disk again.
    private string? FindInMemory(string path)
    {
        var mount = Innermost(_inMemory);
        return mount?.Length > (Innermost(_onDisk)?.Length ?? 0) ? mount : null;

        string? Innermost(IEnumerable<string> mounts) => mounts.Where(m => IsWithin(path, m)).MaxBy(m => m.Length);
    }

    private static bool IsWithin(string path, string directory) =>
        path == directory || path.StartsWith($"{directory}/", StringComparison.Ordinal);

    private string Archive(string path) => $"containers/{containerId}/archive?path={Uri.EscapeDataString(path)}";

    private DockerException InMemory(string mount) => Failure(
        $"'{mount}' is kept in memory, and only processes of the container see its files. Take another directory, and copy between the two "
        + "with ExecuteAsync while the container runs.");

    private DockerException NoDirectory(string path) => Failure($"'{path}' is not a directory.");

    private DockerException Failure(string reason) => DockerException.FailedTo(operation, reason);
}
