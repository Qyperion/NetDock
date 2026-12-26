namespace NetDock.Tests.Fakes;

/// <summary>Tests that change the environment variables or the current directory of this process, which all other tests share.
/// They run one after another and never beside another test.</summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class ProcessStateCollection;
