using System.Text.Json.Nodes;
using Protostar.Cli.Agents;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The <c>--json</c> objects of the skill and agent changes, and <c>delete --harness-home</c> (cli#343).</summary>
public sealed class SkillsAgentsJsonTests
{
    private static readonly Uri Registry = new("https://registry.example");
    private static readonly string Home = Path.Combine(Path.GetTempPath(), "protostar-json-home");
    private static readonly string Other = Path.Combine(Path.GetTempPath(), "protostar-json-other");

    private static JsonObject Printed(JsonNode node)
    {
        var line = SessionsJson.Serialize(node);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain("null", line);
        return JsonNode.Parse(line)!.AsObject();
    }

    private static SkillTarget Skill(Guid? projectId = null, params string[] copies) => new(
        Registry, "token", new RegistrySkill("money-math", null, 3, "hash", DateTimeOffset.UnixEpoch, projectId, projectId is null ? null : "alpha", Id: Guid.NewGuid()),
        [.. copies.Select(c => new LocalSkillCopy(c, new SkillLedgerEntry("hash", 3, "money-math", projectId), false))], null);

    private static AgentTarget Agent(Guid? projectId = null, params string[] copies) => new(
        Registry, "token", new RegistryAgent("linter", 2, "hash", projectId, null, 1),
        [.. copies.Select(c => new LocalAgentCopy(c, new AgentLedgerEntry("hash", 2, "linter", projectId), false))]);

    [Fact]
    public void A_skill_rename_prints_both_names_the_push_and_each_copy()
    {
        var target = Skill(null, Path.Combine(Home, "skills", "money-math"));
        var result = new SkillRenameResult(
            target, "cash-math", null,
            [new LocalCopyRename(Path.Combine(Home, "skills", "money-math"), Path.Combine(Home, "skills", "cash-math"), true, null)],
            new SkillPushOutcome(SkillPushStatus.Created, 4, null));

        var record = Printed(SkillChangeJson.RenamedRecord(result));

        Assert.Equal("skill", (string?)record["type"]);
        Assert.Equal("cash-math", (string?)record["name"]);
        Assert.Equal("money-math", (string?)record["previousName"]);
        Assert.True((bool)record["renamed"]!);
        Assert.Equal(4, (int)record["push"]!["version"]!);
        Assert.Equal(Path.Combine(Home, "skills", "money-math"), (string?)record["copies"]![0]!["previousPath"]);
        Assert.True((bool)record["copies"]![0]!["renamed"]!);
    }

    [Fact]
    public void A_skill_rename_whose_SKILL_md_was_not_pushed_says_why()
    {
        var result = new SkillRenameResult(Skill(), "cash-math", null, [], new SkillPushOutcome(SkillPushStatus.Refused, null, "too large"));

        var record = Printed(SkillChangeJson.RenamedRecord(result));

        Assert.Equal("too large", (string?)record["push"]!["error"]);
        Assert.Empty(record["copies"]!.AsArray());
    }

    [Fact]
    public void An_agent_rename_names_a_moved_file_and_one_with_changes_still_to_push()
    {
        var file = Path.Combine(Home, "agents", "linter.md");
        var result = new AgentRenameResult(
            Agent(null, file), "checker", null, [],
            [new LocalAgentRename(file, true, null, AlreadyNamed: true, Edited: true, MovedTo: Path.Combine(Home, "agents", "checker.md"))]);

        var record = Printed(AgentChangeJson.RenamedRecord(result));

        Assert.Equal("agent", (string?)record["type"]);
        Assert.Equal("linter", (string?)record["previousName"]);
        Assert.Equal(Path.Combine(Home, "agents", "checker.md"), (string?)record["copies"]![0]!["path"]);
        Assert.Equal(file, (string?)record["copies"]![0]!["previousPath"]);
        Assert.True((bool)record["copies"]![0]!["unpushedChanges"]!);
    }

    [Fact]
    public void An_edit_that_changed_nothing_prints_the_version_it_started_from()
    {
        var draft = new SkillDraft(Skill(Guid.NewGuid()), "/tmp/draft/SKILL.md", [], [], 3);

        var record = Printed(SkillChangeJson.EditedRecord(new SkillEditResult(draft, EditOutcome.Unchanged)));

        Assert.Equal("unchanged", (string?)record["outcome"]);
        Assert.Equal(3, (int)record["version"]!);
        Assert.Equal("alpha", (string?)record["project"]);
        Assert.False(record.ContainsKey("copies"));
    }

    [Fact]
    public void Harness_home_keeps_only_the_personal_copies_under_it()
    {
        var mine = Path.Combine(Home, "skills", "money-math");
        var theirs = Path.Combine(Other, "skills", "money-math");

        Assert.Equal([mine], Skill(null, mine, theirs).Within(Home).Copies.Select(c => c.Path));
        Assert.Equal(2, Skill(null, mine, theirs).Within(null).Copies.Count);
        Assert.Equal([Path.Combine(Home, "agents", "linter.md")], Agent(null, Path.Combine(Home, "agents", "linter.md"), Path.Combine(Other, "agents", "linter.md")).Within(Home).Copies.Select(c => c.Path));
    }

    [Fact]
    public void Harness_home_leaves_a_project_skills_copies_alone()
    {
        var checkout = Path.Combine(Other, "repo", ".claude", "skills", "money-math");

        Assert.Single(Skill(Guid.NewGuid(), checkout).Within(Home).Copies);
    }

    [Fact]
    public void A_folder_is_not_under_a_sibling_that_starts_with_its_name()
    {
        Assert.False(LocalPaths.IsUnder(Home, Home + "-2" + Path.DirectorySeparatorChar + "x"));
        Assert.False(LocalPaths.IsUnder(Home, Home));
        Assert.True(LocalPaths.IsUnder(Home + Path.DirectorySeparatorChar, Path.Combine(Home, "x")));
    }
}
