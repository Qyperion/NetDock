namespace NetDock.Containers;

/// <summary>What the library and the engine tell each other about a command in a container.</summary>
internal static class ExecMessages
{
    internal sealed record Command
    {
        public required IReadOnlyList<string> Cmd { get; init; }

        public required IReadOnlyList<string> Env { get; init; }

        public string? User { get; init; }

        public string? WorkingDir { get; init; }

        public bool AttachStdout => true;

        public bool AttachStderr => true;
    }

    internal sealed record Created
    {
        public required string Id { get; init; }
    }

    internal sealed record Progress
    {
        public required bool Running { get; init; }

        /// <summary>Null as long as the command runs.</summary>
        public int? ExitCode { get; init; }
    }
}
