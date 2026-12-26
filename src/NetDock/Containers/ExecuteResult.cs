namespace NetDock.Containers;

/// <summary>The outcome of a command that ran in a container.</summary>
/// <param name="ExitCode">The exit code of the command.</param>
/// <param name="Output">All of its standard output, read as UTF-8. That damages binary output: let the command write it to a file,
/// and get that with <see cref="DockerContainer.ReadFileAsync"/> or <see cref="DockerContainer.CopyFromAsync"/>.</param>
/// <param name="Error">All of its standard error, read as UTF-8.</param>
public sealed record ExecuteResult(int ExitCode, string Output, string Error)
{
    /// <summary>Begins the message of a failure, for example <c>'redis-cli' in container 'db'</c>. Two results are equal
    /// without it.</summary>
    internal string Command { get; init; } = "The command in the container";

    /// <summary>Turns a nonzero exit code into an exception.</summary>
    /// <returns>This result, when the exit code is zero.</returns>
    /// <exception cref="DockerException">The exit code is not zero. The message names the program and the container and has the
    /// code and both outputs. The arguments are not in it, because they can be secrets.</exception>
    public ExecuteResult EnsureSuccess() => ExitCode == 0 ? this : throw ToException();

    /// <summary>Whether both have the same exit code and the same outputs.</summary>
    /// <param name="other">The other result.</param>
    public bool Equals(ExecuteResult? other) => other is not null && (ExitCode, Output, Error) == (other.ExitCode, other.Output, other.Error);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(ExitCode, Output, Error);

    internal DockerException ToException() =>
        new($"{Command} ended with exit code {ExitCode}.{Section("Standard output", Output)}{Section("Standard error", Error)}");

    private static string Section(string title, string text) => $"\n{title}:{(text.Length == 0 ? " empty" : $"\n{text.TrimEnd()}")}";
}
