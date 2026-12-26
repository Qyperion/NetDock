// snippet: GettingStarted.NUnit
using NUnit.Framework;
// endsnippet

namespace Documentation.Examples.WithNUnit;

// snippet: GettingStarted.NUnit
[SetUpFixture]
public sealed class SharedContainers
{
    public static RedisFixture Redis { get; } = new();

    [OneTimeSetUp]
    public ValueTask StartAsync() => Redis.InitializeAsync();

    [OneTimeTearDown]
    public ValueTask RemoveAsync() => Redis.DisposeAsync();
}
// endsnippet
