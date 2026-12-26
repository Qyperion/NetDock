using NetDock.Cli;

namespace NetDock;

/// <summary>Refuses options that can never work, before anything is sent or started.</summary>
internal static class OptionCheck
{
    /// <summary>Tells which names are one environment variable on this system.</summary>
    public static StringComparer SameVariable { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Says which option is wrong and why, for example <c>ContainerOptions.Image is empty.</c></summary>
    /// <typeparam name="TOptions">The type that has the option.</typeparam>
    /// <param name="option">The name of the property.</param>
    /// <param name="problem">The rest of the sentence, without the full stop.</param>
    /// <param name="parameter">The parameter with which the caller gave the options.</param>
    public static ArgumentException Invalid<TOptions>(string option, string problem, string parameter = "options") =>
        new($"{typeof(TOptions).Name}.{option} {problem}.", parameter);

    /// <summary>Refuses an empty text, for example from a variable that is not set on this machine. Docker would silently take it for
    /// null, which is the way to leave an option out.</summary>
    /// <inheritdoc cref="Invalid{TOptions}"/>
    public static void ThrowIfBlank<TOptions>(string? value, string option, string parameter = "options")
    {
        if (value is not null && string.IsNullOrWhiteSpace(value))
            throw Invalid<TOptions>(option, "is empty", parameter);
    }

    /// <summary>Refuses a null in a list, for example from a variable that is not set on this machine. Docker would take it for an empty
    /// text.</summary>
    /// <inheritdoc cref="Invalid{TOptions}"/>
    public static void ThrowIfNullIn<TOptions>(IReadOnlyList<string> values, string option)
    {
        if (values.Any(v => v is null))
            throw Invalid<TOptions>(option, "has a null in it");
    }

    /// <summary>Checks environment variables, labels or build arguments. Docker would end a key at the first <c>=</c> and so take
    /// it for another one.</summary>
    /// <inheritdoc cref="Invalid{TOptions}"/>
    /// <exception cref="ArgumentException">A key is empty or has a <c>=</c> in it, or a value is null.</exception>
    public static void ThrowIfInvalid<TOptions>(IDictionary<string, string> values, string option, string parameter = "options")
    {
        if (values.ContainsKey(""))
            throw Invalid<TOptions>(option, "has an empty key", parameter);

        // The rest of such a key can be a password, written there instead of into the value.
        if (values.Keys.FirstOrDefault(k => k.Contains('=')) is { } key)
            throw Invalid<TOptions>(option, $"has a key with '=' in it, which begins with '{key.Split('=')[0]}'", parameter);

        // For example from a variable that is not set on this machine.
        if (values.FirstOrDefault(v => v.Value is null).Key is { } name)
            throw Invalid<TOptions>(option, $"has no value for '{name}'", parameter);
    }

    /// <summary>Checks what the <c>docker</c> command gets as environment variables. For those that the library sets or removes itself,
    /// it would get another value or none.</summary>
    /// <param name="values">The variables.</param>
    /// <param name="option">The name of the property.</param>
    /// <param name="advice">Goes on after the reason why such a name is refused, and says what to do instead.</param>
    /// <exception cref="ArgumentException">Also for names that are one variable on this system.</exception>
    public static void ThrowIfInvalidForCommand<TOptions>(IDictionary<string, string> values, string option, string advice = "")
    {
        ThrowIfInvalid<TOptions>(values, option);
        if (values.Keys.Intersect(DockerCli.OwnVariables, SameVariable).FirstOrDefault() is { } own)
            throw Invalid<TOptions>(
                option,
                $"has the key '{own}'. The docker command gets it as an environment variable, and the library sets or removes this one itself{advice}");

        // Docker would give all of them the value of the last one.
        if (values.Keys.GroupBy(k => k, SameVariable).FirstOrDefault(g => g.Count() > 1) is { } same)
            throw Invalid<TOptions>(
                option, $"has the keys {string.Join(" and ", same.Select(k => $"'{k}'"))}, which are one environment variable on Windows");
    }
}
