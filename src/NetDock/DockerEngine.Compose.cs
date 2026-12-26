using NetDock.Cli;
using NetDock.Compose;

using System.Net;

namespace NetDock;

public sealed partial class DockerEngine
{
    // How the docker command itself refuses the option that the plugin would know.
    private const string MissingPlugin = "exit code 125.\nunknown flag: --project-name";

    /// <summary>Starts the services of Compose files with <c>docker compose up</c>, as a project of their own.</summary>
    /// <remarks>
    /// <para>Needs the <c>docker</c> command in <c>PATH</c> and its <c>compose</c> plugin, version 2.19 or newer. Returns when the
    /// containers run, not when they are ready: <see cref="DockerComposeProject.GetContainerAsync"/> gives each of them with its
    /// <c>Wait…</c> methods. Images are pulled and built as the files say, and dependencies between services count. All that has no time
    /// limit.</para>
    /// <para>A start that fails or is cancelled removes what it has created before it throws. That takes a few seconds, because the
    /// engine still finishes what the command has asked for.</para>
    /// <para>When Compose warns, for example about a variable that is not set, the warning goes to
    /// <see cref="DockerEngineOptions.Log"/>.</para>
    /// </remarks>
    /// <param name="options">What to start. The same options may serve several calls.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <returns>The project. Disposing it removes what Compose created for it, except an image to which the files give a
    /// name.</returns>
    /// <exception cref="ArgumentException">An option can never work, for example a file that does not exist or a malformed name. The
    /// message names the option. Nothing was started.</exception>
    /// <exception cref="DockerException">
    /// <para>There is already a project with the name in <see cref="ComposeOptions.ProjectName"/>, or another start has replaced this one
    /// meanwhile (<see cref="HttpStatusCode.Conflict"/>).</para>
    /// <para>Or the command failed, and then the message has the last lines of its output and the end of the log of each container
    /// that has failed, without the values of <see cref="ComposeOptions.SecretEnvironment"/>. Or there is no such command or no such
    /// plugin.</para>
    /// </exception>
    public async Task<DockerComposeProject> StartComposeProjectAsync(ComposeOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ComposeOptionsValidator.Validate(options);
        cancellationToken.ThrowIfCancellationRequested();
        // Compose would take the name of the directory, and so the project of somebody who works there.
        var project = options.ProjectName is { } name
            ? new DockerComposeProject(this, name)
            : new DockerComposeProject(this, $"netdock-{Guid.NewGuid().ToString("N")[..12]}", options.Files[0]);
        var operation = $"start {project.Label}";
        if (options.ProjectName is not null)
        {
            var existing = await project.FindPartsAsync(cancellationToken).ConfigureAwait(false);
            if (existing.Count > 0 && !options.ReplaceExisting)
                throw DockerException.FailedTo(
                    operation,
                    $"there is one with this name already. It has {existing}. Set {nameof(ComposeOptions)}.{nameof(options.ReplaceExisting)} to "
                    + $"remove it with its data, or leave out {nameof(ComposeOptions)}.{nameof(options.ProjectName)} to get a new name.",
                    status: HttpStatusCode.Conflict);

            if (existing.Count > 0)
                await project.RemoveWhenSettledAsync(new ComposeOutput(), cancellationToken).ConfigureAwait(false);

            // Not cancelled, because then nobody would know whether the engine has created the volume.
            if (!await project.TryTakeNameAsync(CancellationToken.None).ConfigureAwait(false))
                throw DockerException.FailedTo(operation, "another start has just taken this name.", status: HttpStatusCode.Conflict);
        }

        string[] arguments =
        [
            "compose", "--project-name", project.Name,
            // ComposeOutput reads this format, and COMPOSE_PROGRESS can ask for another one.
            "--progress", "plain",
            .. options.Files.SelectMany(f => new[] { "--file", Path.GetFullPath(f) }),
            "up", "--detach",
            .. options.Build ? new[] { "--build" } : [],
            "--", .. options.Services,
        ];
        var output = new ComposeOutput();
        var mask = new SecretMask(options.SecretEnvironment.Values);
        try
        {
            await Cli.RunAsync(operation, arguments, options.SecretEnvironment, cancellationToken, output.Add, options.Environment)
                .ConfigureAwait(false);
        }
        catch (DockerException exception) when (exception.Message.Contains(MissingPlugin, StringComparison.Ordinal))
        {
            await project.DisposeAsync().ConfigureAwait(false);
            throw DockerException.FailedTo(operation, "the 'docker' command has no 'compose' plugin.", exception);
        }
        catch (Exception exception)
        {
            var wasCancelled = exception is not DockerException;
            var report = wasCancelled ? "" : await project.ReportFailuresAsync().ConfigureAwait(false);
            await CleanUpAsync(token => project.RemoveWhenSettledAsync(output, token)).ConfigureAwait(false);
            if (wasCancelled)
                throw;

            // Not before: another start first removes the containers of this one, which is when the command fails, and then takes the name.
            if (await project.WasReplacedAsync().ConfigureAwait(false))
                throw Replaced(exception);

            throw new DockerException(
                AddLostWarnings(exception.Message, output.Warnings.Select(mask.Apply)) + mask.Apply(report), exception.InnerException);
        }
        finally
        {
            foreach (var warning in output.Warnings)
                Options.Log?.Invoke(mask.Apply(warning));
        }

        return await project.WasReplacedAsync().ConfigureAwait(false) ? throw Replaced(cause: null) : project;

        DockerException Replaced(Exception? cause) =>
            DockerException.FailedTo(operation, "another start has replaced it meanwhile.", cause, HttpStatusCode.Conflict);
    }

    // The message has only the last lines of the output, and a warning at the beginning is often the reason, such as a variable that is
    // not set.
    private static string AddLostWarnings(string message, IEnumerable<string> warnings)
    {
        var lost = warnings.Distinct().Where(w => !message.Contains(w, StringComparison.Ordinal)).Select(w => $"\n{w}");
        var firstLine = message.Split('\n')[0].Length;
        return message.Insert(firstLine, string.Concat(lost));
    }
}
