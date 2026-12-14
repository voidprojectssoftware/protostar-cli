using Protostar.Cli.Mcp;

namespace Protostar.Cli.Unit;

/// <summary>A machine with or without a <c>claude</c> command, whatever the one running the tests has.</summary>
/// <param name="path">What <see cref="Find"/> returns; <c>null</c> for no command.</param>
internal sealed class FakeClaudeCommand(string? path = null) : IClaudeCommand
{
    public string? Find() => path;

    public (int ExitCode, string Output) Run(string executable, IReadOnlyList<string> arguments, string? configDir, string? workingDirectory = null, string? input = null) =>
        throw new InvalidOperationException("Looking for the harness must not run claude.");
}
