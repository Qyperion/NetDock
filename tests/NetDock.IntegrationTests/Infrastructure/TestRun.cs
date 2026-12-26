namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>Marks everything that this run creates. Runs at the same time on one engine stay apart by it, and the run removes
/// at its end what its tests left behind.</summary>
internal static class TestRun
{
    public const string LabelName = "integration-test-run";

    private static int _names;

    public static string Id { get; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>The label with its value, as the <c>docker</c> command takes it.</summary>
    public static string Label => $"{LabelName}={Id}";

    /// <summary>A name that nothing else on the engine has, for example <c>test-1a2b3c4d-network-7</c>.</summary>
    public static string UniqueName(string purpose) => $"test-{Id}-{purpose}-{Interlocked.Increment(ref _names)}";
}
