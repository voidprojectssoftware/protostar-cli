using System.Text.Json.Nodes;
using Protostar.Cli.Agents;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Machines;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The <c>--json</c> objects of <c>projects link</c> and <c>unlink</c>, <c>machines rename</c>, and <c>clusters create</c>, <c>rename</c>, <c>add</c> and <c>remove</c> (cli#343).</summary>
public sealed class ProjectsClustersJsonTests
{
    private static readonly RemoteCluster Team = new()
    {
        Id = Guid.Parse("44444444-4444-4444-8444-444444444444"),
        Name = "team",
        CreatedAt = DateTimeOffset.Parse("2026-12-01T10:00:00Z"),
        Skills = [new RemoteClusterMember(Guid.Parse("55555555-5555-4555-8555-555555555555"), "notes")],
    };

    private static JsonObject Printed(JsonNode node)
    {
        var line = SessionsJson.Serialize(node);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain("null", line);
        return JsonNode.Parse(line)!.AsObject();
    }

    [Fact]
    public void A_link_prints_the_registrys_change_the_folder_and_what_stayed_behind()
    {
        var facts = new ProjectFacts("/work/app", "/work/app", true, false, "c1", ["c1"], "main", [], "/work/app", "/work/app", "");
        var change = new ProjectLinkChange
        {
            Outcome = "linked",
            Project = new RemoteProject { ProjectId = Guid.Parse("66666666-6666-4666-8666-666666666666"), Name = "app", RecognisedBy = "link", Folder = "/work/app" },
            MovedSkills = ["notes"],
        };
        var result = new ProjectLinkResult(facts, new Uri("https://registry.example"), change, ProjectFailure.None, null,
            LeftSkills: [new SkillLeftBehind("old", LeftSkillFate.StillLinked)], LeftFrom: "other");

        var record = Printed(ProjectPresenter.ChangeRecord(result, change));

        Assert.Equal("linked", (string?)record["outcome"]);
        Assert.Equal("app", (string?)record["project"]!["name"]);
        Assert.Equal("notes", (string?)record["movedSkills"]![0]);
        Assert.Equal("/work/app", (string?)record["folder"]);
        Assert.Equal("""{"from":"other","skills":[{"name":"old","fate":"stillLinked"}],"agents":[]}""", record["leftBehind"]!.ToJsonString());
    }

    [Fact]
    public void An_unlink_with_nothing_left_behind_has_no_leftBehind()
    {
        var facts = new ProjectFacts("/work/app", "/work/app", false, false, null, [], "", [], null, null, "");
        var change = new ProjectLinkChange { Outcome = "nothingToUnlink", Project = new RemoteProject { Name = "app", RecognisedBy = "folder", Folder = "/work/app" } };

        var record = Printed(ProjectPresenter.ChangeRecord(new ProjectLinkResult(facts, null, change, ProjectFailure.None, null), change));

        Assert.Equal("nothingToUnlink", (string?)record["outcome"]);
        Assert.False(record.ContainsKey("leftBehind"));
    }

    [Fact]
    public void A_machine_rename_that_matched_several_is_ambiguous_and_one_that_matched_none_not_found()
    {
        var a = new RemoteMachine(Guid.NewGuid(), "box", "linux", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        var several = new MachineRenameResult(SessionSyncFailure.None, "'box' could mean 2 machines.", null, Guid.Empty, null, "new", false, [a, a]) { Several = true };
        var none = several with { Detail = "No machine has the id or name 'box'.", Several = false };

        Assert.True(several.NoMatch);
        Assert.True(none.NoMatch);
        Assert.Equal("ambiguous", MachinesPresenter.Ambiguous);
    }

    [Fact]
    public void Clusters_create_prints_the_cluster_as_clusters_show_does()
    {
        var record = Printed(ClusterPresenter.Record(Team));

        Assert.Equal(["id", "name", "createdAt", "skills", "agents", "projects", "configurations"], record.Select(p => p.Key));
        Assert.Equal("notes", (string?)record["skills"]![0]!["name"]);
    }

    [Fact]
    public void Clusters_rename_adds_the_previous_name()
    {
        var record = Printed(ClusterPresenter.RenamedRecord("old-team", Team));

        Assert.Equal("team", (string?)record["name"]);
        Assert.Equal("old-team", (string?)record["previousName"]);
    }

    [Fact]
    public void Clusters_add_prints_the_cluster_after_and_what_changed()
    {
        var change = new ClusterChange(Team, [new ClusterItem(ClusterItemKind.Skill, "notes")], [new ClusterItem(null, "app")]) { Created = true };

        var record = Printed(ClusterPresenter.ChangeRecord(change));

        Assert.Equal("team", (string?)record["cluster"]!["name"]);
        Assert.Equal("""[{"kind":"skill","name":"notes"}]""", record["changed"]!.ToJsonString());
        Assert.Equal("""[{"name":"app"}]""", record["unchanged"]!.ToJsonString());
        Assert.True((bool)record["created"]!);
    }

    [Fact]
    public void Clusters_remove_that_created_nothing_has_no_created()
    {
        var record = Printed(ClusterPresenter.ChangeRecord(new ClusterChange(Team, [], [new ClusterItem(ClusterItemKind.Project, "app")])));

        Assert.False(record.ContainsKey("created"));
        Assert.Empty(record["changed"]!.AsArray());
    }

    [Fact]
    public void An_item_that_could_mean_several_is_ambiguous_with_its_candidates()
    {
        var id = Guid.Parse("77777777-7777-4777-8777-777777777777");
        var refusal = new ClusterRefusal(ClusterRefusal.ItemAmbiguous, "'app' could mean 2 items.", new ClusterItem(null, "app"),
            [new ClusterCandidate(ClusterItemKind.Project, id, "app", false), new ClusterCandidate(ClusterItemKind.Skill, id, "app", true)]);

        var (code, extra) = ClusterPresenter.RefusedItem(refusal);

        Assert.Equal("ambiguous", code);
        Assert.Equal("""{"name":"app"}""", extra["item"]!.ToJsonString());
        Assert.Equal($$"""{"kind":"project","id":"{{id}}","name":"app"}""", extra["candidates"]![0]!.ToJsonString());
        Assert.Equal("refused", ClusterPresenter.RefusedItem(refusal with { Type = ClusterRefusal.ConfigurationTaken, Candidates = null }).Code);
    }
}
