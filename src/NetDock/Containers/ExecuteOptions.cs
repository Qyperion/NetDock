namespace NetDock.Containers;

/// <summary>What is different for a command that <see cref="DockerContainer.ExecuteAsync"/> or
/// <see cref="DockerContainer.WaitForCommandAsync"/> runs. By default it runs like the process of the container.</summary>
/// <remarks>Equality compares <see cref="Environment"/> by reference, so even a copy made with <c>with</c> is not equal to its
/// original.</remarks>
public sealed record ExecuteOptions
{
    /// <summary>The user that runs the command: a name or id, with a group after a colon if needed. Null keeps the user of the
    /// container.</summary>
    public string? User { get; init; }

    /// <summary>The directory in which the command starts, as an absolute path. Null keeps that of the container.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Environment variables, added to those of the container. One with the same name replaces that of the
    /// container.</summary>
    /// <remarks>Their values are not in exceptions and not in <see cref="DockerEngineOptions.Log"/>.</remarks>
    public IDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    // For "with". The generated constructor would share the dictionary, so a change of the copy would change the original.
    private ExecuteOptions(ExecuteOptions original)
    {
        User = original.User;
        WorkingDirectory = original.WorkingDirectory;
        Environment = new Dictionary<string, string>(original.Environment);
    }
}
