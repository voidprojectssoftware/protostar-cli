using System.Text.Json.Nodes;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The <c>--json</c> output of <c>memories create</c>, <c>edit</c>, <c>move</c> and <c>pull</c> (cli#343).</summary>
public sealed class MemoriesJsonTests
{
    private static readonly Uri Registry = new("https://registry.example");

    private static JsonObject Printed(JsonNode node)
    {
        var line = SessionsJson.Serialize(node);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain("null", line);
        return JsonNode.Parse(line)!.AsObject();
    }

    [Fact]
    public void A_saved_edit_prints_its_version_and_this_machines_copies()
    {
        var id = Guid.NewGuid();
        var result = new MemoryChangeResult(MemoryChangeOutcome.Written, SessionSyncFailure.None, null, Registry)
        {
            Path = "notes/deploy.md",
            ProjectName = "alpha",
            Id = id,
            Version = 4,
            Updated = ["/home/me/.claude/projects/a/memory/notes/deploy.md"],
            NotUpdated = [("/home/me/.claude/projects/b/memory/notes/deploy.md", "changed here")],
        };

        var record = Printed(MemoryJson.ChangeRecord(result, create: false));

        Assert.Equal("saved", (string?)record["outcome"]);
        Assert.Equal(id.ToString(), (string?)record["id"]);
        Assert.Equal(4, (int)record["version"]!);
        Assert.Equal("""[{"file":"/home/me/.claude/projects/b/memory/notes/deploy.md","reason":"changed here"}]""", record["notUpdated"]!.ToJsonString());
    }

    [Theory]
    [InlineData(true, false, "created")]
    [InlineData(true, true, "alreadyStored")]
    [InlineData(false, true, "alreadyStored")]
    public void A_written_file_says_whether_it_was_new(bool create, bool alreadyStored, string outcome)
    {
        var result = new MemoryChangeResult(MemoryChangeOutcome.Written, SessionSyncFailure.None, null, Registry) { Path = "a.md", Version = 1, AlreadyStored = alreadyStored };

        Assert.Equal(outcome, (string?)Printed(MemoryJson.ChangeRecord(result, create))["outcome"]);
    }

    [Fact]
    public void Nothing_sent_is_unchanged_without_a_version()
    {
        var record = Printed(MemoryJson.ChangeRecord(new MemoryChangeResult(MemoryChangeOutcome.NothingChanged, SessionSyncFailure.None, null, Registry) { Path = "a.md" }, create: true));

        Assert.Equal("unchanged", (string?)record["outcome"]);
        Assert.False(record.ContainsKey("version"));
        Assert.False(record.ContainsKey("updated"));
    }

    [Fact]
    public void A_merge_names_the_file_it_went_into_and_the_id_moved()
    {
        var moved = Guid.NewGuid();
        var into = Guid.NewGuid();
        var answer = new MemoryMoveAnswer
        {
            Id = into,
            ProjectId = Guid.NewGuid(),
            ProjectName = "protostar",
            Path = "ports.md",
            Merged = true,
            From = new MemoryMoveOrigin { ProjectId = Guid.NewGuid(), ProjectName = "void-projects", Path = "protostar-ports.md" },
        };
        var result = new MemoryMoveResult(MemoryMoveOutcome.Merged, SessionSyncFailure.None, null, Registry, new MemoryMoveRequest(null, moved, "protostar", "ports.md", true), answer);

        var record = Printed(MemoryJson.MoveRecord(result));

        Assert.Equal("merged", (string?)record["outcome"]);
        Assert.Equal(into.ToString(), (string?)record["id"]);
        Assert.Equal(moved.ToString(), (string?)record["mergedFrom"]);
        Assert.Equal("void-projects", (string?)record["from"]!["project"]);
        Assert.Equal("protostar-ports.md", (string?)record["from"]!["path"]);
    }

    [Fact]
    public void A_project_with_no_checkout_here_is_a_notHere_record()
    {
        var id = Guid.NewGuid();

        var record = Printed(MemoryJson.NotHereRecord(new MemoryPullAbsent(id, "beta", 3)));

        Assert.Equal($$"""{"type":"notHere","projectId":"{{id}}","project":"beta","files":3}""", record.ToJsonString());
    }
}
