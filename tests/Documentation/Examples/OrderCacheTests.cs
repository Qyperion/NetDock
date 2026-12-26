namespace Documentation.Examples;

// snippet: GettingStarted.Tests
public sealed class OrderCacheTests(RedisFixture redis) : IClassFixture<RedisFixture>
{
    [Fact]
    public async Task GetAsync_SavedOrder_ReturnsItsState()
    {
        var cache = new OrderCache(redis.Address);
        await cache.SetAsync("42", "paid");

        Assert.Equal("paid", await cache.GetAsync("42"));
    }
}
// endsnippet

/// <summary>Takes the place of the attribute of xUnit, so the examples are compiled and do not run.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class FactAttribute : Attribute;

/// <summary>Stands for the class of the reader that is tested.</summary>
internal sealed class OrderCache(string address)
{
    private readonly Dictionary<string, string> _states = new() { ["address"] = address };

    public Task SetAsync(string order, string state) => Task.FromResult(_states[order] = state);

    public Task<string> GetAsync(string order) => Task.FromResult(_states[order]);
}
