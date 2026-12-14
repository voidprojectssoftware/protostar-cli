using Protostar.Cli.Mcp;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="McpRegistrar"/>, with a fake <c>claude</c> so no real Claude Code is started.</summary>
public sealed class McpRegistrarTests
{
    private readonly FakeClaude _claude = new();

    [Fact]
    public void Registers_at_user_scope_with_the_full_path_to_this_binary()
    {
        var result = Register();

        Assert.Equal(McpRegistrationOutcome.Registered, result.Outcome);
        Assert.Equal(
            ["mcp get protostar", "mcp add --scope user protostar -- /opt/protostar/protostar mcp"],
            _claude.Calls.Select(c => c.Arguments));
        Assert.Equal("claude mcp add --scope user protostar -- /opt/protostar/protostar mcp", result.Command);
    }

    [Fact]
    public void An_existing_registration_is_left_as_it_is()
    {
        _claude.Registered = true;

        var result = Register();

        Assert.Equal(McpRegistrationOutcome.AlreadyRegistered, result.Outcome);
        Assert.Equal(["mcp get protostar"], _claude.Calls.Select(c => c.Arguments));
    }

    [Fact]
    public void Without_claude_the_command_is_handed_back_and_nothing_runs()
    {
        _claude.Path = null;

        var result = Register();

        Assert.Equal(McpRegistrationOutcome.NoClaudeCommand, result.Outcome);
        Assert.Empty(_claude.Calls);
        Assert.Equal("claude mcp add --scope user protostar -- /opt/protostar/protostar mcp", result.Command);
    }

    [Fact]
    public void A_failed_add_says_what_claude_printed()
    {
        _claude.AddExit = 1;

        var result = Register();

        Assert.Equal(McpRegistrationOutcome.Failed, result.Outcome);
        Assert.Equal("boom", result.Detail);
    }

    [Fact]
    public void A_harness_home_becomes_claudes_config_dir_and_is_quoted_in_the_command()
    {
        var result = Register(harnessHome: "/tmp/my home/.claude", self: "/opt/my tools/protostar");

        Assert.All(_claude.Calls, c => Assert.Equal("/tmp/my home/.claude", c.ConfigDir));
        Assert.Equal(
            "CLAUDE_CONFIG_DIR='/tmp/my home/.claude' claude mcp add --scope user protostar -- '/opt/my tools/protostar' mcp",
            result.Command);
    }

    private McpRegistrationResult Register(string? harnessHome = null, string self = "/opt/protostar/protostar") =>
        new McpRegistrar(_claude, () => self).Register(harnessHome);

    private sealed class FakeClaude : IClaudeCommand
    {
        public string? Path { get; set; } = "/usr/bin/claude";
        public bool Registered { get; set; }
        public int AddExit { get; set; }
        public List<(string Arguments, string? ConfigDir)> Calls { get; } = [];

        public string? Find() => Path;

        public (int ExitCode, string Output) Run(string executable, IReadOnlyList<string> arguments, string? configDir, string? workingDirectory = null, string? input = null)
        {
            Calls.Add((string.Join(' ', arguments), configDir));
            return arguments[1] == "get"
                ? (Registered ? 0 : 1, Registered ? "protostar: ..." : "No MCP server found with name: protostar")
                : (AddExit, AddExit == 0 ? "Added" : "boom\n");
        }
    }
}
