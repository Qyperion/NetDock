namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>For the <c>SkipType</c> of tests that need Windows, or another system.</summary>
public static class Platform
{
    public static bool IsWindows => OperatingSystem.IsWindows();
}
