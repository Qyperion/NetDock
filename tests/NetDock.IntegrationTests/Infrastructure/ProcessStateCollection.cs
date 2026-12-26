namespace NetDock.IntegrationTests.Infrastructure;

/// <summary>Tests that change the environment variables of this process, which the <c>docker</c> command of all other tests gets
/// too. They never run beside another test.</summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class ProcessStateCollection;
