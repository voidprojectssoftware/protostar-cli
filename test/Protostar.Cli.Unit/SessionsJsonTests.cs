using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The <c>--json</c> records and error codes of the <c>sessions</c> commands (docs/reference/json-output.md).</summary>
public sealed class SessionsJsonTests
{
    private const string SessionId = "6f83525b-790f-4654-944d-ba3b0c96453e";

    private static readonly LocalTranscript Subagent =
        new("claude-code", $"{SessionId}.agent-a1", TranscriptKind.Subagent, SessionId, "/h/projects/p/s/subagents/agent-a1.jsonl", null);

    [Fact]
    public void Every_failure_has_its_own_documented_code()
    {
        var codes = Enum.GetValues<SessionSyncFailure>().Where(f => f != SessionSyncFailure.None).Select(SessionsJson.Code).ToList();

        Assert.Equal(
            ["invalid_registry", "unknown_harness", "not_signed_in", "session_expired", "registry_unreachable", "registry_incompatible", "read_only_token", "no_cluster"],
            codes);
        Assert.Null(SessionsJson.Code(SessionSyncFailure.None));
    }

    // cli#308: a list the registry could not complete is never printed as an array, which a script would take for the whole list.
    [Fact]
    public void A_skills_list_that_failed_is_the_error_object_with_this_machines_skills_inside()
    {
        var here = new DiscoveredSkill { Name = "solo", Scope = SkillScope.Global, Path = "/skills/solo" };

        var failed = SessionsJson.FailedListObject(SessionsJson.RegistryUnreachable, "The registry did not answer.", [SkillJson.LocalRecord(here)]);

        var parsed = JsonNode.Parse(SessionsJson.Serialize(failed));
        Assert.IsType<JsonObject>(parsed);
        Assert.Equal("registry_unreachable", (string?)parsed!["error"]!["code"]);
        Assert.Equal("The registry did not answer.", (string?)parsed["error"]!["message"]);
        var local = Assert.Single(parsed["local"]!.AsArray())!.AsObject();
        Assert.Equal("solo", (string?)local["name"]);
        Assert.False(local.ContainsKey("complete"));
    }

    [Fact]
    public void A_status_record_names_the_transcript_by_its_key_and_its_session_by_parent_key()
    {
        var status = new TranscriptStatus(Subagent, 300, 100, 200, false, null, DateTimeOffset.Parse("2026-11-19T10:00:00Z"));

        var record = SessionsJson.StatusRecord(status).AsObject();

        Assert.Equal($"{SessionId}.agent-a1", (string?)record["key"]);
        Assert.Equal(SessionId, (string?)record["parentKey"]);
        Assert.False(record.ContainsKey("id"));
        Assert.Equal("subagent", (string?)record["kind"]);
        Assert.Equal("newContent", (string?)record["state"]);
        Assert.Equal(200, (long?)record["bytesPending"]);
        // Absent values are left out, not written as null.
        Assert.False(record.ContainsKey("lastBackedUpAt"));
        Assert.False(record.ContainsKey("verified"));
    }

    [Fact]
    public void A_push_record_says_what_happened_with_a_camel_case_result()
    {
        var outcome = new TranscriptSyncOutcome(Subagent, TranscriptSyncStatus.UpToDate, 0, 0, false, null,
            new VerifiedBackup(BackupCheck.Confirmed, 1, 300));

        var record = SessionsJson.PushRecord(outcome).AsObject();

        Assert.Equal("upToDate", (string?)record["result"]);
        Assert.Equal("confirmed", (string?)record["verified"]!["check"]);
        Assert.False(record.ContainsKey("message"));
    }

    [Fact]
    public void A_list_record_from_a_registry_without_ids_names_the_session_by_its_key()
    {
        var row = new ListedSession(new RemoteTranscript { Harness = "claude-code", Key = SessionId, Kind = "session", Title = "t" }, null);

        var record = SessionsJson.ListRecord(row).AsObject();

        // A registry too old to give the id: the key alone names it.
        Assert.False(record.ContainsKey("id"));
        Assert.Equal(SessionId, (string?)record["key"]);
        Assert.False(record.ContainsKey("pending"));
    }

    [Fact]
    public void A_list_record_gives_the_registry_id_first_as_id_and_the_harness_key_as_key()
    {
        var registryId = Guid.NewGuid();
        var row = new ListedSession(new RemoteTranscript { Id = registryId, Harness = "claude-code", Key = SessionId, Kind = "session" }, null);

        var record = SessionsJson.ListRecord(row).AsObject();

        Assert.Equal(("id", registryId), (record.First().Key, record["id"]!.GetValue<Guid>()));
        Assert.Equal(SessionId, (string?)record["key"]);
        Assert.False(record.ContainsKey("registryId"));
    }

    [Fact]
    public void A_list_record_carries_stored_bytes_beside_length_only_when_the_registry_gives_them()
    {
        var registry = System.Text.Json.JsonSerializer.Deserialize<RemoteTranscript>(
            """{"harness":"claude-code","key":"k","kind":"session","length":40960,"storedBytes":9000}""", TranscriptJson.Options)!;
        var older = registry with { StoredBytes = null };

        var record = SessionsJson.ListRecord(new ListedSession(registry, null)).AsObject();
        var olderRecord = SessionsJson.ListRecord(new ListedSession(older, null)).AsObject();

        Assert.Equal((40960L, 9000L), (record["length"]!.GetValue<long>(), record["storedBytes"]!.GetValue<long>()));
        Assert.False(olderRecord.ContainsKey("storedBytes"));
        // sessions show's first record carries the list record, so it says the same.
        Assert.Equal(9000L, SessionsJson.SessionRecord(registry, null)["session"]!["storedBytes"]!.GetValue<long>());
    }
}
