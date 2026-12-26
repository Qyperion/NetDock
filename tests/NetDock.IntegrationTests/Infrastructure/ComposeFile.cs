namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>Parts of the Compose files of the tests.</summary>
internal static class ComposeFile
{
    /// <summary>The label of this run. It has to be on everything in the files, so that nothing stays behind when a test
    /// fails.</summary>
    public static string Labels { get; } = $$"""labels: { {{TestRun.LabelName}}: "{{TestRun.Id}}" }""";

    /// <summary>For a service that only has to run.</summary>
    public static string Sleep { get; } = $"command: sleep 600, init: true, {Labels}";

    /// <summary>For files without networks of their own.</summary>
    public static string DefaultNetwork { get; } = $$"""networks: { default: { {{Labels}} } }""";
}
