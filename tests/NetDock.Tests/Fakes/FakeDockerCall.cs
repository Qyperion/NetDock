namespace NetDock.Tests.Fakes;

/// <summary>What a program was started with.</summary>
internal sealed record FakeDockerCall(IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment)
{
    /// <summary>The value that follows this option.</summary>
    public string ArgumentAfter(string option) => Arguments.SkipWhile(a => a != option).Skip(1).First();

    /// <summary>The variables that differ from those of this process, without the ones that every command gets. Null for one that the
    /// program did not get.</summary>
    public IReadOnlyDictionary<string, string?> ChangedVariables
    {
        get
        {
            var own = System.Environment.GetEnvironmentVariables();
            return Environment.Keys.Union(own.Keys.Cast<string>())
                .Where(n => !n.StartsWith("DOCKER_", StringComparison.Ordinal) && n is not ("COMPOSE_BAKE" or "COMPOSE_ANSI"))
                .Where(n => Environment.GetValueOrDefault(n) != (string?)own[n])
                .ToDictionary(n => n, n => Environment.GetValueOrDefault(n));
        }
    }
}
