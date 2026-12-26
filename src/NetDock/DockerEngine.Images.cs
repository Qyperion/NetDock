using NetDock.Containers;
using NetDock.Images;

using System.Collections.ObjectModel;

namespace NetDock;

public sealed partial class DockerEngine
{
    /// <summary>Builds an image with <c>docker build</c>, so BuildKit, <c>.dockerignore</c> and registry logins work as on
    /// the command line.</summary>
    /// <remarks>
    /// <para>Needs the <c>docker</c> command in <c>PATH</c> and its buildx plugin. Cancelling stops the build.</para>
    /// <para>Give builds that can run at the same time tags of their own: an engine with the containerd image store drops an image
    /// as soon as another build takes its tag, even one that changes nothing.</para>
    /// </remarks>
    /// <param name="options">What to build.</param>
    /// <param name="cancellationToken">Cancels the build.</param>
    /// <returns>The image. Its <see cref="DockerImage.Id"/> is the one for <see cref="ContainerOptions.Image"/>.</returns>
    /// <exception cref="ArgumentException">The tag, a path or the target is empty, a build argument or a secret has no name, no value
    /// or a <c>=</c> in its name, or an argument is in both <see cref="ImageBuildOptions.Arguments"/> and
    /// <see cref="ImageBuildOptions.SecretArguments"/>. Or
    /// <see cref="ImageBuildOptions.SecretArguments"/> has a name that its description excludes. The message names the option. No
    /// build was started.</exception>
    /// <exception cref="DockerException">The build failed, or there is no <c>docker</c> command or no temporary directory. After a
    /// failed build the message ends with the last lines of its output, without the values of
    /// <see cref="ImageBuildOptions.SecretArguments"/> and <see cref="ImageBuildOptions.Secrets"/>.</exception>
    public async Task<DockerImage> BuildImageAsync(ImageBuildOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ImageBuildOptionsValidator.Validate(options);

        // Full paths: docker looks for a relative Dockerfile in the current directory and takes a context like "-a" for an option.
        var context = Path.GetFullPath(options.ContextPath);
        // Under names of their own, because a key can be a variable that the command itself reads.
        var secrets = options.Secrets.Select((s, i) => (Id: s.Key, Variable: $"NETDOCK_SECRET_{i}", s.Value)).ToArray();
        string[] arguments =
        [
            // A builder with a driver of its own keeps the image to itself without --load.
            "--load", "--progress", "plain",
            "--tag", options.Tag,
            "--file", Path.GetFullPath(options.Dockerfile ?? "Dockerfile", context),
            .. options.Target is { } target ? ["--target", target] : Array.Empty<string>(),
            .. options.Arguments.SelectMany(a => new[] { "--build-arg", $"{a.Key}={a.Value}" }),
            // Without a value docker takes it from its environment.
            .. options.SecretArguments.SelectMany(a => new[] { "--build-arg", a.Key }),
            .. secrets.SelectMany(s => new[] { "--secret", $"id={s.Id},env={s.Variable}" }),
            context,
        ];

        var variables = options.SecretArguments.Concat(secrets.Select(s => KeyValuePair.Create(s.Variable, s.Value))).ToDictionary();
        var id = await Cli.BuildAsync($"build image '{options.Tag}'", arguments, variables, cancellationToken).ConfigureAwait(false);
        return new DockerImage(this, id, options.Tag);
    }

    /// <summary>Pulls an image with <c>docker pull</c>, also when the engine already has it, with the registry logins of
    /// the command line. Calls for one image at the same time share one pull.</summary>
    /// <remarks>Needs the <c>docker</c> command in <c>PATH</c>. <see cref="ContainerOptions.PullPolicy"/> pulls a missing
    /// image without this call.</remarks>
    /// <param name="image">The image, for example <c>redis:alpine</c>; without a tag, <c>latest</c>.</param>
    /// <param name="cancellationToken">Cancels the wait for the image. The pull itself stops when no other call waits for
    /// it.</param>
    /// <exception cref="ArgumentException"><paramref name="image"/> is empty.</exception>
    /// <exception cref="DockerException">The pull failed, or there is no <c>docker</c> command.</exception>
    public async Task PullImageAsync(string image, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        await _pullAsync(image, cancellationToken).ConfigureAwait(false);
    }

    private Task PullOnceAsync(string image, CancellationToken cancellationToken) => Cli.RunAsync(
        $"pull image '{image}'",
        // Without "--" an image named "--help" would be an option, with which docker pulls nothing and succeeds.
        ["pull", "--quiet", "--", image],
        ReadOnlyDictionary<string, string>.Empty,
        cancellationToken);
}
