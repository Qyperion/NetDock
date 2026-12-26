namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>Sets environment variables of this process, and gives them their old values back when it is disposed. Only for tests
/// in the <see cref="ProcessStateCollection"/>.</summary>
internal sealed class EnvironmentVariables : IDisposable
{
    private readonly Dictionary<string, string?> _old = [];

    public string? this[string name]
    {
        set
        {
            _old.TryAdd(name, Environment.GetEnvironmentVariable(name));
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    public void Dispose()
    {
        foreach (var (name, value) in _old)
            Environment.SetEnvironmentVariable(name, value);
    }
}
