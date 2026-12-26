using System.Globalization;

namespace NetDock;

/// <summary>How long something may take: which values make sense, and how messages write them.</summary>
internal static class TimeLimit
{
    /// <summary>What is wrong with a limit outside of <see cref="IsValid"/>. Ends a sentence that names it.</summary>
    public const string Requirement = "has to be more than zero and at most 49 days, or Timeout.InfiniteTimeSpan";

    // A timer can measure less than one day more.
    private static readonly TimeSpan Longest = TimeSpan.FromDays(49);

    public static bool IsValid(TimeSpan limit) => limit == Timeout.InfiniteTimeSpan || (limit > TimeSpan.Zero && limit <= Longest);

    /// <returns>Both one after the other. Infinite if one of them is, or if no timer can measure the sum.</returns>
    public static TimeSpan Add(TimeSpan limit, TimeSpan extra) =>
        limit == Timeout.InfiniteTimeSpan || extra == Timeout.InfiniteTimeSpan || extra > Longest - limit ? Timeout.InfiniteTimeSpan : limit + extra;

    /// <returns>For example <c>1.5 s</c>.</returns>
    public static string InSeconds(this TimeSpan time) => string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.###} s");

    /// <returns>For example <c>1500 ms</c>.</returns>
    public static string InMilliseconds(this TimeSpan time) => string.Create(CultureInfo.InvariantCulture, $"{time.TotalMilliseconds:F0} ms");
}
