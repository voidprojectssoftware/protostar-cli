using Protostar.Cli.Mcp;

namespace Protostar.Cli.Harness.ClaudeCode;

/// <summary>
/// The Claude Code provider: the <see cref="IHarness"/> core (identity and detection). Each capability
/// lives in a sibling partial file: hooks in <c>ClaudeCodeHarness.Hooks.cs</c>
/// (<see cref="IHookCapability"/>), skill discovery in <c>ClaudeCodeHarness.Skills.cs</c>
/// (<see cref="ISkillCapability"/>).
/// </summary>
internal sealed partial class ClaudeCodeHarness : IHarness
{
    private readonly IClaudeCodeSkillParser _parser;
    private readonly IClaudeCodeSkillMapper _mapper;
    private readonly IClaudeCommand _claude;
    private readonly string _home;

    // DoNotVerify: a home folder that does not exist would otherwise come back empty, and `.claude` would land in the
    // current folder, usually someone's checkout.
    public ClaudeCodeHarness(IClaudeCodeSkillParser parser, IClaudeCodeSkillMapper mapper, IClaudeCommand claude)
        : this(parser, mapper, claude, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify))
    {
    }

    /// <summary>For tests: looks for <c>.claude</c> in <paramref name="home"/>, since Windows does not take the home folder from the environment.</summary>
    internal ClaudeCodeHarness(IClaudeCodeSkillParser parser, IClaudeCodeSkillMapper mapper, IClaudeCommand claude, string home)
    {
        _parser = parser;
        _mapper = mapper;
        _claude = claude;
        _home = home;
    }

    public string Id => "claude-code";
    public string DisplayName => "Claude Code";

    public bool TryLocate(string? rootOverride, out HarnessLocation location)
    {
        var (configDir, explicitSource, pinned) = ResolveConfigDir(rootOverride);
        location = new HarnessLocation(configDir, Path.Combine(configDir, "settings.json"), pinned);

        // Claude Code creates its folder on first run, so in a fresh container the command is the only sign of it.
        return explicitSource || Directory.Exists(configDir) || _claude.Find() is not null;
    }

    // Resolution order: --harness-home > PROTOSTAR_HARNESS_ROOT > CLAUDE_CONFIG_DIR > ~/.claude.
    // Only the first two pin the root: CLAUDE_CONFIG_DIR is the harness's own setting, not a protostar override.
    private (string dir, bool explicitSource, bool pinned) ResolveConfigDir(string? rootOverride)
    {
        if (!string.IsNullOrWhiteSpace(rootOverride))
            return (rootOverride, true, true);

        var generic = Environment.GetEnvironmentVariable("PROTOSTAR_HARNESS_ROOT");
        if (!string.IsNullOrWhiteSpace(generic))
            return (generic, true, true);

        var claude = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(claude))
            return (claude, true, false);

        return (Path.Combine(_home, ".claude"), false, false);
    }
}
