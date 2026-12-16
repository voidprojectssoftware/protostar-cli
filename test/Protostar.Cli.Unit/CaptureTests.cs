using Protostar.Cli.Capture;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="ICaptureService"/> and the line <see cref="CapturePresenter"/> writes.</summary>
public sealed class CaptureServiceTests
{
    // A directory that exists on every OS, since the service ignores a cwd that is not on disk.
    private static readonly string Cwd = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

    private static readonly string SkillUse =
        $$$"""{"session_id":"s1","cwd":{{{System.Text.Json.JsonSerializer.Serialize(Cwd)}}},"hook_event_name":"PostToolUse","tool_name":"Skill","tool_input":{"skill":"alpha"}}""";

    private static (ICaptureService Sut, FakePush Push) Build(SkillPushRunResult? result = null)
    {
        var push = new FakePush(result ?? Ok(SkillPushStatus.Created, 4));
        return (new CaptureService(push, new SessionCaptureTests.FakeBackground(), new AgentPushTests.FakeAgentPush(), new FakeClusterChoice(), SessionCaptureTests.FakeConfiguration.Of()), push);
    }

    private static SkillPushRunResult Ok(SkillPushStatus status, int? version) => new(
        SkillPushRunFailure.None, null, new Uri("https://registry.test"),
        [new SkillPushEntry(new DiscoveredSkill { Name = "alpha", Scope = SkillScope.Global, Path = "/s/alpha" }, new SkillPushOutcome(status, version, null))]);

    [Fact]
    public async Task A_skill_use_pushes_that_skill_from_the_session_directory()
    {
        var (sut, push) = Build();

        var result = await sut.HandleAsync("PostToolUse", SkillUse, CancellationToken.None);

        Assert.Equal(CaptureAction.SkillBackedUp, result.Action);
        var request = Assert.Single(push.Requests);
        Assert.Equal(["alpha"], request.Names);
        Assert.Equal(Cwd, request.ProjectStart);
        Assert.False(request.Force);
        Assert.True(request.FromHook);
    }

    [Fact]
    public async Task Events_other_than_PostToolUse_are_ignored()
    {
        var (sut, push) = Build();

        var result = await sut.HandleAsync("SessionStart", SkillUse, CancellationToken.None);

        Assert.Equal(CaptureAction.Ignored, result.Action);
        Assert.Empty(push.Requests);
    }

    [Fact]
    public async Task A_cwd_that_does_not_exist_skips_project_skills_but_still_pushes()
    {
        var (sut, push) = Build();
        var payload = """{"tool_name":"Skill","cwd":"/definitely/not/here","tool_input":{"skill":"alpha"}}""";

        await sut.HandleAsync("PostToolUse", payload, CancellationToken.None);

        Assert.Null(Assert.Single(push.Requests).ProjectStart);
    }

    [Theory]
    [InlineData("PostToolUse", "")]
    [InlineData("PostToolUse", "not json")]
    [InlineData("PostToolUse", """{"tool_name":"Bash","tool_input":{"command":"ls"}}""")]
    [InlineData("PostToolUse", """{"tool_name":"Skill","tool_input":{}}""")]
    [InlineData("PostToolUse", """{"tool_name":"Skill","tool_input":{"skill":"some-plugin:alpha"}}""")]
    public async Task Anything_other_than_a_local_skill_use_is_ignored_without_pushing(string hook, string payload)
    {
        var (sut, push) = Build();

        var result = await sut.HandleAsync(hook, payload, CancellationToken.None);

        Assert.Equal(CaptureAction.Ignored, result.Action);
        Assert.Empty(push.Requests);
    }

    [Fact]
    public async Task A_push_that_throws_becomes_a_failed_capture_not_an_exception()
    {
        var push = new FakePush(null) { Throw = new InvalidOperationException("boom") };
        var sut = new CaptureService(push, new SessionCaptureTests.FakeBackground(), new AgentPushTests.FakeAgentPush(), new FakeClusterChoice(), SessionCaptureTests.FakeConfiguration.Of());

        var result = await sut.HandleAsync("PostToolUse", SkillUse, CancellationToken.None);

        Assert.Equal(CaptureAction.Failed, result.Action);
        Assert.Contains("boom", result.Message);
    }

    [Fact]
    public async Task A_registry_older_than_this_protostar_uses_is_ignored_quietly_not_recorded_as_a_failure()
    {
        // cli#372: every command refuses such a registry with the reason; the hook does nothing and stays quiet.
        var push = new FakePush(null) { Throw = new RegistryOutdatedException("needs registry 0.14.0 or newer", new Uri("https://registry.test")) };
        var sut = new CaptureService(push, new SessionCaptureTests.FakeBackground(), new AgentPushTests.FakeAgentPush(), new FakeClusterChoice(), SessionCaptureTests.FakeConfiguration.Of());

        var result = await sut.HandleAsync("PostToolUse", SkillUse, CancellationToken.None);

        Assert.Equal(CaptureAction.Ignored, result.Action);
        Assert.Null(CapturePresenter.Record(result, "line"));
    }

    [Fact]
    public async Task A_timeout_becomes_a_failed_capture()
    {
        var push = new FakePush(null) { Throw = new OperationCanceledException() };
        var sut = new CaptureService(push, new SessionCaptureTests.FakeBackground(), new AgentPushTests.FakeAgentPush(), new FakeClusterChoice(), SessionCaptureTests.FakeConfiguration.Of());

        var result = await sut.HandleAsync("PostToolUse", SkillUse, CancellationToken.None);

        Assert.Equal(CaptureAction.Failed, result.Action);
        Assert.Contains("Timed out", result.Message);
    }

    [Theory]
    [InlineData((int)SkillPushStatus.Created, 4, "backed up skill 'alpha' as v4", false)]
    [InlineData((int)SkillPushStatus.Unchanged, 4, "skill 'alpha' unchanged", false)]
    [InlineData((int)SkillPushStatus.Refused, null, "not backed up", true)]
    public void Presenter_writes_one_line_logs_only_problems_and_always_exits_zero(
        int status, int? version, string expected, bool logged)
    {
        var result = new CaptureResult(CaptureAction.SkillBackedUp, "alpha", Ok((SkillPushStatus)status, version), null);
        var output = new StringWriter();
        var log = new List<string>();

        var exit = CapturePresenter.Render("PostToolUse", result, output, log.Add, _ => { });

        Assert.Equal(0, exit);
        Assert.Contains(expected, output.ToString());
        Assert.Equal(logged, log.Count == 1);
    }

    [Fact]
    public void A_hook_whose_input_never_ended_writes_and_logs_one_line_and_exits_zero()
    {
        var output = new StringWriter();
        var log = new List<string>();

        var exit = CapturePresenter.RenderUnread("Stop", TimeSpan.FromSeconds(15), output, log.Add);

        Assert.Equal(0, exit);
        Assert.Equal("protostar capture (Stop): the hook's input did not end within 15 seconds, so nothing was backed up." + Environment.NewLine, output.ToString());
        Assert.EndsWith(output.ToString().TrimEnd(), Assert.Single(log));
    }

    [Fact]
    public void Presenter_names_each_scope_when_a_global_and_a_project_skill_share_the_used_name()
    {
        var push = new SkillPushRunResult(SkillPushRunFailure.None, null, new Uri("https://registry.test"),
        [
            new SkillPushEntry(new DiscoveredSkill { Name = "deploy", Scope = SkillScope.Global, Path = "/g/deploy" }, new SkillPushOutcome(SkillPushStatus.Unchanged, 3, null)),
            new SkillPushEntry(new DiscoveredSkill { Name = "deploy", Scope = SkillScope.Project, Path = "/r/.claude/skills/deploy" },
                new SkillPushOutcome(SkillPushStatus.Created, 2, null, Guid.NewGuid(), "github.com/acme/a")),
        ]);

        var line = CapturePresenter.Describe("PostToolUse", new CaptureResult(CaptureAction.SkillBackedUp, "deploy", push, null));

        Assert.Equal("protostar capture (PostToolUse): skill 'deploy': personal unchanged; project (github.com/acme/a) backed up as v2.", line);
    }

    [Fact]
    public void A_hook_backup_into_another_project_names_it_logs_it_and_records_it_as_a_note()
    {
        var notes = Guid.NewGuid();
        var push = new SkillPushRunResult(SkillPushRunFailure.None, null, new Uri("https://registry.test"),
        [
            new SkillPushEntry(new DiscoveredSkill { Name = "deploy", Scope = SkillScope.Project, Path = "/r/.claude/skills/deploy" },
                new SkillPushOutcome(SkillPushStatus.Created, 1, null, notes, "notes", LeftProject: Guid.NewGuid())),
        ]);
        var output = new StringWriter();
        var log = new List<string>();
        var records = new List<CaptureRecord>();

        CapturePresenter.Render("PostToolUse", new CaptureResult(CaptureAction.SkillBackedUp, "deploy", push, null), output, log.Add, records.Add);

        const string line =
            "protostar capture (PostToolUse): backed up skill 'deploy' as v1 in project notes, this folder's project. It last synced as a skill of " +
            "another project, which this folder is no longer in, and has changed here since, so it now belongs to this folder's project. " +
            "`protostar skills list` shows both.";
        Assert.Equal(line + Environment.NewLine, output.ToString());
        Assert.EndsWith(line, Assert.Single(log));
        var record = Assert.Single(records);
        Assert.True(record.Ok);
        Assert.Null(record.Error);
        Assert.Equal(line["protostar capture (PostToolUse): ".Length..], record.Note);
    }

    [Fact]
    public void An_ordinary_hook_backup_is_not_logged_and_records_no_note()
    {
        var records = new List<CaptureRecord>();
        var log = new List<string>();

        CapturePresenter.Render("PostToolUse", new CaptureResult(CaptureAction.SkillBackedUp, "alpha", Ok(SkillPushStatus.Created, 2), null),
            new StringWriter(), log.Add, records.Add);

        Assert.Empty(log);
        Assert.Null(Assert.Single(records).Note);
    }

    [Fact]
    public void Presenter_logs_a_stale_refusal_once_and_not_when_it_is_remembered()
    {
        CaptureResult Stale(bool remembered) => new(CaptureAction.SkillBackedUp, "alpha", new SkillPushRunResult(
            SkillPushRunFailure.None, null, new Uri("https://registry.test"),
            [new SkillPushEntry(new DiscoveredSkill { Name = "alpha", Scope = SkillScope.Global, Path = "/s/alpha" },
                new SkillPushOutcome(SkillPushStatus.Stale, 2, "Changed here and in the registry.", Remembered: remembered))]), null);
        var output = new StringWriter();
        var log = new List<string>();

        CapturePresenter.Render("PostToolUse", Stale(remembered: false), output, log.Add, _ => { });
        CapturePresenter.Render("PostToolUse", Stale(remembered: true), output, log.Add, _ => { });

        Assert.Contains("skills list", Assert.Single(log));
        Assert.Equal(2, output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(l => l.Contains("not backed up: Changed here and in the registry.")));
    }

    [Fact]
    public void Presenter_logs_not_logged_in_but_not_an_unknown_skill()
    {
        var notLoggedIn = new CaptureResult(CaptureAction.SkillBackedUp, "alpha", SkillPushRunResult.Fail(SkillPushRunFailure.NotLoggedIn, null), null);
        var unknown = new CaptureResult(CaptureAction.SkillBackedUp, "alpha", SkillPushRunResult.Fail(SkillPushRunFailure.SkillNotFound, "alpha"), null);
        var log = new List<string>();

        CapturePresenter.Render("PostToolUse", notLoggedIn, TextWriter.Null, log.Add, _ => { });
        CapturePresenter.Render("PostToolUse", unknown, TextWriter.Null, log.Add, _ => { });

        Assert.Contains("not signed in", Assert.Single(log));
    }

    private sealed class FakePush(SkillPushRunResult? result) : ISkillPushService
    {
        public List<SkillPushRequest> Requests { get; } = [];
        public Exception? Throw { get; init; }

        public Task<SkillPushRunResult> PushAsync(SkillPushRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (Throw is not null)
                throw Throw;
            return Task.FromResult(result!);
        }
    }
}

/// <summary>Tests for the file-backed <see cref="SkillLedger"/>, redirected to a temp config dir.</summary>
[Collection("ProtostarConfigDir")]
public sealed class SkillLedgerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pstar-ledger-").FullName;
    private readonly string? _previous = Environment.GetEnvironmentVariable("PROTOSTAR_CONFIG_DIR");

    public SkillLedgerTests() => Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", _dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", _previous);
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Records_survive_a_new_instance_and_are_scoped_by_registry()
    {
        var a = new Uri("https://a.test");
        var b = new Uri("https://b.test");
        new SkillLedger().Record(a, "/skills/alpha", new SkillLedgerEntry("abc", 2));

        var ledger = new SkillLedger();

        Assert.Equal(new SkillLedgerEntry("abc", 2), ledger.Get(a, "/skills/alpha/"));
        Assert.Null(ledger.Get(b, "/skills/alpha"));
        Assert.Null(ledger.Get(a, "/skills/beta"));
    }

    [Fact]
    public void A_refusal_survives_a_new_instance_and_older_records_read_without_one()
    {
        var registry = new Uri("https://a.test");
        // A record as an earlier CLI wrote it, with no refusal fields; keyed by full path as the ledger keys them.
        var old = Path.GetFullPath("/skills/old");
        File.WriteAllText(Path.Combine(_dir, "skill-ledger.json"), System.Text.Json.JsonSerializer.Serialize(
            new Dictionary<string, Dictionary<string, object?>>
            {
                ["https://a.test"] = new() { [old] = new { ContentHash = "abc", Version = 2, Name = "old", ProjectId = (Guid?)null } },
            }));
        new SkillLedger().Record(registry, "/skills/alpha", new SkillLedgerEntry("abc", 1, "alpha", null, "def", 3));

        var ledger = new SkillLedger();

        Assert.Equal(new SkillLedgerEntry("abc", 1, "alpha", null, "def", 3), ledger.Get(registry, "/skills/alpha"));
        Assert.Equal(new SkillLedgerEntry("abc", 2, "old"), ledger.Get(registry, "/skills/old"));
    }

    [Fact]
    public void A_corrupt_ledger_reads_as_empty_and_is_overwritten()
    {
        File.WriteAllText(Path.Combine(_dir, "skill-ledger.json"), "{not json");
        var ledger = new SkillLedger();
        var registry = new Uri("https://a.test");

        Assert.Null(ledger.Get(registry, "/skills/alpha"));
        ledger.Record(registry, "/skills/alpha", new SkillLedgerEntry("abc", 1));
        Assert.NotNull(ledger.Get(registry, "/skills/alpha"));
    }
}
