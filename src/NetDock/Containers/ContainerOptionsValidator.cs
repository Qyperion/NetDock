using NetDock.Engine;

namespace NetDock.Containers;

/// <summary>Finds options that no engine can fulfil, before anything is sent.</summary>
internal static class ContainerOptionsValidator
{
    /// <param name="options">The options of the container.</param>
    /// <param name="isOnThisMachine">See <see cref="EngineEndpoint.IsOnThisMachine"/>.</param>
    /// <exception cref="ArgumentException">An option can never work. The message begins with its name.</exception>
    public static void Validate(ContainerOptions options, bool isOnThisMachine)
    {
        if (string.IsNullOrWhiteSpace(options.Image))
            throw Invalid(nameof(options.Image), "is empty");

        if (options.Name is { } name && !IsName(name))
            throw Invalid(
                nameof(options.Name),
                $"'{name}' is malformed: a name has at least two characters, which are Latin letters, digits, '_', '.' and '-', and begins "
                + "with a letter or a digit");

        if (options is { ReplaceExisting: true, Name: null })
            throw Invalid(nameof(options.ReplaceExisting), $"needs {nameof(ContainerOptions)}.{nameof(options.Name)}");

        OptionCheck.ThrowIfBlank<ContainerOptions>(options.User, nameof(options.User));
        OptionCheck.ThrowIfBlank<ContainerOptions>(options.WorkingDirectory, nameof(options.WorkingDirectory));
        OptionCheck.ThrowIfBlank<ContainerOptions>(options.Network, nameof(options.Network));
        OptionCheck.ThrowIfNullIn<ContainerOptions>(options.Entrypoint, nameof(options.Entrypoint));
        OptionCheck.ThrowIfNullIn<ContainerOptions>(options.Command, nameof(options.Command));
        OptionCheck.ThrowIfNullIn<ContainerOptions>(options.NetworkAliases, nameof(options.NetworkAliases));

        if (options.Ports.SelectMany(p => new[] { p.ContainerPort, p.HostPort }).FirstOrDefault(p => p is < 1 or > 65535) is { } port)
            throw Invalid(nameof(options.Ports), $"has the port {port}, but ports go from 1 to 65535");

        if (options.NetworkAliases.Count > 0 && options.Network is null)
            throw Invalid(nameof(options.NetworkAliases), $"needs {nameof(ContainerOptions)}.{nameof(options.Network)}");

        if (options.BindMounts.Any(m => string.IsNullOrWhiteSpace(m.HostPath)))
            throw Invalid(nameof(options.BindMounts), $"has an empty {nameof(BindMount.HostPath)}");

        if (options.BindMounts.Any(m => string.IsNullOrWhiteSpace(m.ContainerPath)))
            throw Invalid(nameof(options.BindMounts), $"has an empty {nameof(BindMount.ContainerPath)}");

        // Engines refuse a missing path, but Docker Desktop creates an empty directory in place of a Windows path.
        if (OperatingSystem.IsWindows() && isOnThisMachine)
        {
            var paths = options.BindMounts.Select(m => ContainerCreateBody.ToEnginePath(m.HostPath));
            if (paths.FirstOrDefault(p => !p.StartsWith('/') && !Path.Exists(p)) is { } missing)
                throw Invalid(nameof(options.BindMounts), $"has the {nameof(BindMount.HostPath)} '{missing}', which does not exist");
        }

        // The engine would create an anonymous volume.
        if (options.Volumes.Any(v => string.IsNullOrWhiteSpace(v.VolumeName)))
            throw Invalid(nameof(options.Volumes), $"has an empty {nameof(VolumeMount.VolumeName)}");

        if (options.Volumes.Any(v => string.IsNullOrWhiteSpace(v.ContainerPath)))
            throw Invalid(nameof(options.Volumes), $"has an empty {nameof(VolumeMount.ContainerPath)}");

        if (options.Volumes.Select(v => v.VolumeName).FirstOrDefault(n => n.Contains('/') || n.Contains('\\')) is { } path)
            throw Invalid(
                nameof(options.Volumes),
                $"has the {nameof(VolumeMount.VolumeName)} '{path}', which is a path. A directory of the host belongs in {nameof(options.BindMounts)}");

        OptionCheck.ThrowIfInvalid<ContainerOptions>(options.Environment, nameof(options.Environment));
        OptionCheck.ThrowIfInvalid<ContainerOptions>(options.Labels, nameof(options.Labels));

        if (options.Tmpfs.ContainsKey(""))
            throw Invalid(nameof(options.Tmpfs), "has an empty key");

        var mounted = options.Volumes.Select(v => v.ContainerPath).Concat(options.BindMounts.Select(m => m.ContainerPath));
        if (options.Tmpfs.Keys.Select(p => p.TrimEnd('/')).Intersect(mounted.Select(p => p.TrimEnd('/'))).FirstOrDefault() is { } hidden)
            throw Invalid(
                nameof(options.Tmpfs), $"has the path '{hidden}', which a volume or a bind mount has, too. Docker would keep its files in memory");
    }

    private static bool IsName(string name) =>
        name.Length > 1 && char.IsAsciiLetterOrDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

    private static ArgumentException Invalid(string option, string problem) => OptionCheck.Invalid<ContainerOptions>(option, problem);
}
