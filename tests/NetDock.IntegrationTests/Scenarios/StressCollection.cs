namespace NetDock.IntegrationTests.Scenarios;

/// <summary>Tests that load the engine and measure this process. They never run beside another test.</summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class StressCollection;
