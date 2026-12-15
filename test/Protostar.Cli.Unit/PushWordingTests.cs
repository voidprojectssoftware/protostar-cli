using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>A push says what happened to each skill: new, updated to its new version, or unchanged (cli#348).</summary>
public sealed class PushWordingTests
{
    private static readonly HarnessCatalog Catalog = new([new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand())]);

    private static SkillPushEntry Entry(string name, SkillPushStatus status, int version) =>
        new(new DiscoveredSkill { Name = name, Scope = SkillScope.Global, Path = $"/s/{name}" }, new SkillPushOutcome(status, version, null));

    [Fact]
    public void An_edit_pushed_says_updated_to_its_version_not_new()
    {
        var output = Render(new SkillPushRunResult(SkillPushRunFailure.None, null, new Uri("https://registry.test"), [Entry("jun-standup", SkillPushStatus.Created, 2)]));

        Assert.Contains("updated to v2", output);
        Assert.Contains("Backed up to https://registry.test: 1 updated.", output);
        Assert.DoesNotContain("new", output);
    }

    [Fact]
    public void A_first_version_is_new_and_the_summary_counts_each_kind_leaving_out_zeros()
    {
        var output = Render(new SkillPushRunResult(SkillPushRunFailure.None, null, new Uri("https://registry.test"),
            [Entry("brew", SkillPushStatus.Created, 1), Entry("deploy", SkillPushStatus.Created, 4), Entry("notes", SkillPushStatus.Unchanged, 3)]));

        Assert.Contains("new (v1)", output);
        Assert.Contains("updated to v4", output);
        Assert.Contains("unchanged (v3)", output);
        Assert.Contains("Backed up to https://registry.test: 1 new, 1 updated, 1 unchanged.", output);
    }

    private static string Render(SkillPushRunResult result)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 120;
        using (FlowConsole.Capture(console))
            SkillPushPresenter.Render(result, Catalog, _ => { });
        return output.ToString().Replace("\r", "");
    }
}
