namespace NSkyLabs.ProtonDrive.Sync.Tests;

/// <summary>
/// Tests that redirect <see cref="Console.Out"/> and <see cref="Console.Error"/> (through
/// <see cref="Cli.Mcp.CommandCapture"/>). The console is shared by the whole process, so these run one class at a time
/// instead of in parallel.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConsoleCollection
{
    public const string Name = "Console";
}
