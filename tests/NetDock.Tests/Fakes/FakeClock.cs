namespace NetDock.Tests.Fakes;

/// <summary>A clock that stands still until the test sets it or something waits. A wait moves it forward and is over at
/// once.</summary>
internal sealed class FakeClock : TimeProvider
{
    public TimeSpan Time { get; set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Time.Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Time += dueTime;
        callback(state);
        return base.CreateTimer(_ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }
}
