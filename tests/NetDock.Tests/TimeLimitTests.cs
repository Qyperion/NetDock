namespace NetDock.Tests;

public sealed class TimeLimitTests
{
    private static readonly TimeSpan Longest = TimeSpan.FromDays(49);

    [Fact]
    public void IsValid_LongestTime_CanBeMeasuredByATimer()
    {
        // Act
        using var timer = new CancellationTokenSource(Longest);

        // Assert
        Assert.True(TimeLimit.IsValid(Longest));
        Assert.False(TimeLimit.IsValid(Longest + TimeSpan.FromTicks(1)));
    }

    [Fact]
    public void Add_TwoLimits_IsTheirSumOrInfinite()
    {
        // Arrange
        var second = TimeSpan.FromSeconds(1);

        // Act
        TimeSpan[] sums =
        [
            TimeLimit.Add(second, second),
            TimeLimit.Add(Longest - second, second),
            TimeLimit.Add(Longest, second),
            TimeLimit.Add(Longest, TimeSpan.MaxValue),
            TimeLimit.Add(Timeout.InfiniteTimeSpan, second),
            TimeLimit.Add(second, Timeout.InfiniteTimeSpan),
        ];

        // Assert
        var infinite = Timeout.InfiniteTimeSpan;
        Assert.Equal([2 * second, Longest, infinite, infinite, infinite, infinite], sums);
    }
}
