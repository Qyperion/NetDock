using System.Diagnostics;

namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>Waits for what Docker does in its own time and tells nobody.</summary>
internal static class Eventually
{
    /// <summary>How long a test waits for what should happen at once. Only a hang takes longer, also on a busy machine.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);

    /// <summary>Asks until the answer is yes, and fails the test when it never comes.</summary>
    /// <param name="what">What the test waits for. The message names it, for example <c>the container has started again</c>.</param>
    /// <param name="isTrueAsync">Whether it has happened.</param>
    public static async Task IsTrueAsync(string what, Func<Task<bool>> isTrueAsync)
    {
        var start = Stopwatch.GetTimestamp();
        while (!await isTrueAsync())
        {
            Assert.True(Stopwatch.GetElapsedTime(start) < Limit, $"Still not true after {Limit.TotalSeconds} s: {what}.");
            await Task.Delay(10);
        }
    }
}
