namespace NetDock.Images;

/// <summary>Finds options with which no build can work, before the <c>docker</c> command starts.</summary>
internal static class ImageBuildOptionsValidator
{
    /// <exception cref="ArgumentException">An option can never work. The message begins with its name.</exception>
    public static void Validate(ImageBuildOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Tag))
            throw Invalid(nameof(options.Tag), "is empty");

        if (string.IsNullOrWhiteSpace(options.ContextPath))
            throw Invalid(nameof(options.ContextPath), "is empty");

        OptionCheck.ThrowIfBlank<ImageBuildOptions>(options.Dockerfile, nameof(options.Dockerfile));
        OptionCheck.ThrowIfBlank<ImageBuildOptions>(options.Target, nameof(options.Target));
        OptionCheck.ThrowIfInvalid<ImageBuildOptions>(options.Arguments, nameof(options.Arguments));
        OptionCheck.ThrowIfInvalid<ImageBuildOptions>(options.Secrets, nameof(options.Secrets));
        OptionCheck.ThrowIfInvalidForCommand<ImageBuildOptions>(
            options.SecretArguments, nameof(options.SecretArguments), $". A value that is no secret can go into {nameof(options.Arguments)}");
        if (options.Arguments.Keys.Intersect(options.SecretArguments.Keys).FirstOrDefault() is { } name)
            throw Invalid(nameof(options.SecretArguments), $"has the key '{name}', which {nameof(options.Arguments)} has too");
    }

    private static ArgumentException Invalid(string option, string problem) => OptionCheck.Invalid<ImageBuildOptions>(option, problem);
}
