namespace NetDock.Tests.Fakes;

/// <summary>The checkout in which the tests were built.</summary>
internal static class Repository
{
    /// <summary>The directory of the solution.</summary>
    public static string Root { get; } = FindRoot();

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "NetDock.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException($"There is no NetDock.slnx above '{AppContext.BaseDirectory}'.");
    }
}
