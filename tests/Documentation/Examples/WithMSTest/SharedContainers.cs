// snippet: GettingStarted.MSTest
using Microsoft.VisualStudio.TestTools.UnitTesting;
// endsnippet

// xUnit, which this project also has, uses the same names.
using TestClassAttribute = Microsoft.VisualStudio.TestTools.UnitTesting.TestClassAttribute;
using TestContext = Microsoft.VisualStudio.TestTools.UnitTesting.TestContext;

namespace Documentation.Examples.WithMSTest;

// snippet: GettingStarted.MSTest
[TestClass]
public static class SharedContainers
{
    public static RedisFixture Redis { get; } = new();

    [AssemblyInitialize]
    public static ValueTask StartAsync(TestContext _) => Redis.InitializeAsync();

    [AssemblyCleanup]
    public static ValueTask RemoveAsync() => Redis.DisposeAsync();
}
// endsnippet
