namespace NetDock.Compose;

/// <summary>Finds options with which no project can start, before anything is sent or started.</summary>
internal static class ComposeOptionsValidator
{
    /// <exception cref="ArgumentException">An option can never work. The message begins with its name.</exception>
    public static void Validate(ComposeOptions options)
    {
        if (options.Files.Count == 0)
            throw Invalid(nameof(options.Files), "is empty");

        if (options.Files.Any(string.IsNullOrWhiteSpace))
            throw Invalid(nameof(options.Files), "has an empty path");

        if (options.Files.Select(Path.GetFullPath).FirstOrDefault(f => !File.Exists(f)) is { } missing)
            throw Invalid(nameof(options.Files), $"has the path '{missing}', where there is no file");

        // Compose would take an empty name for that of the directory.
        if (options.ProjectName is { } name && !IsProjectName(name))
            throw Invalid(
                nameof(options.ProjectName),
                $"'{name}' is malformed: a name consists of lowercase Latin letters, digits, '_' and '-', and begins with a letter or a digit");

        if (options is { ReplaceExisting: true, ProjectName: null })
            throw Invalid(nameof(options.ReplaceExisting), $"needs {nameof(ComposeOptions)}.{nameof(options.ProjectName)}");

        OptionCheck.ThrowIfNullIn<ComposeOptions>(options.Services, nameof(options.Services));
        ThrowIfInvalid(options.Environment, nameof(options.Environment));
        ThrowIfInvalid(options.SecretEnvironment, nameof(options.SecretEnvironment));
        if (options.SecretEnvironment.Keys.Intersect(options.Environment.Keys, OptionCheck.SameVariable).FirstOrDefault() is { } both)
            throw Invalid(nameof(options.SecretEnvironment), $"has the key '{both}', which {nameof(options.Environment)} has too");
    }

    private static void ThrowIfInvalid(IDictionary<string, string> variables, string name)
    {
        OptionCheck.ThrowIfInvalidForCommand<ComposeOptions>(variables, name);
        ThrowIfIgnored(variables, name, "COMPOSE_FILE", nameof(ComposeOptions.Files));
        ThrowIfIgnored(variables, name, "COMPOSE_PROJECT_NAME", nameof(ComposeOptions.ProjectName));
    }

    // The options of the command come before these variables.
    private static void ThrowIfIgnored(IDictionary<string, string> variables, string name, string variable, string option)
    {
        if (variables.ContainsKey(variable))
            throw Invalid(name, $"has the key '{variable}', which Compose ignores here. Use {nameof(ComposeOptions)}.{option}");
    }

    private static bool IsProjectName(string name) =>
        name.Length > 0
        && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '-')
        && char.IsAsciiLetterOrDigit(name[0]);

    private static ArgumentException Invalid(string option, string problem) => OptionCheck.Invalid<ComposeOptions>(option, problem);
}
