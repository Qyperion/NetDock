using System.Diagnostics;

namespace NetDock.Tests.Fakes;

/// <summary>Waits for what no task tells the test.</summary>
internal static class Eventually
{
    /// <summary>How long a test waits for what should happen at once. Only a hang takes longer, also on a busy machine.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);

    /// <summary>Asks until the answer is yes, and fails the test when it never comes.</summary>
    /// <param name="what">What the test waits for. The message names it, for example <c>the command has started</c>.</param>
    /// <param name="isTrue">Whether it has happened.</param>
    public static async Task IsTrueAsync(string what, Func<bool> isTrue)
    {
        var start = Stopwatch.GetTimestamp();
        while (!isTrue())
        {
            Assert.True(Stopwatch.GetElapsedTime(start) < Limit, $"Still not true after {Limit.TotalSeconds} s: {what}.");
            await Task.Delay(10);
        }
    }
}
