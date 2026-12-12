using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>When Claude Code counts as present (#172). The fake command throws if it is run, and nothing here may create a folder.</summary>
public sealed class ClaudeCodeLocateTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("protostar-locate-").FullName;

    private string DotClaude => Path.Combine(_home, ".claude");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void No_folder_and_no_command_is_not_present()
    {
        Assert.False(Harness(claude: null).TryLocate(null, out _));
        Assert.False(Directory.Exists(DotClaude));
    }

    [Fact]
    public void The_folder_alone_is_enough()
    {
        Directory.CreateDirectory(DotClaude);

        Assert.True(Harness(claude: null).TryLocate(null, out var location));
        Assert.Equal(DotClaude, location.ConfigDir);
    }

    [Fact]
    public void The_command_alone_is_enough_and_looking_creates_nothing()
    {
        var harness = Harness(claude: "/usr/local/bin/claude");

        Assert.True(harness.TryLocate(null, out var location));

        Assert.Equal((DotClaude, false), (location.ConfigDir, location.Pinned));
        Assert.Empty(harness.DiscoverSkills(location, null));
        Assert.Empty(harness.DiscoverAgents(location, null));
        Assert.Empty(harness.LocateProjectFolders(location));
        Assert.Empty(harness.LocateTranscripts(location));
        Assert.Equal(HookChange.Unchanged, harness.RemoveHooks(location, dryRun: false).Change);
        Assert.False(Directory.Exists(DotClaude));
    }

    [Fact]
    public void A_named_folder_is_enough_before_it_exists()
    {
        var named = Path.Combine(_home, "elsewhere");

        Assert.True(Harness(claude: null).TryLocate(named, out var location));
        Assert.Equal((named, true), (location.ConfigDir, location.Pinned));
        Assert.False(Directory.Exists(named));
    }

    private ClaudeCodeHarness Harness(string? claude) =>
        new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand(claude), _home);
}
