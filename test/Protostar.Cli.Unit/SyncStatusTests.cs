using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Protostar.Cli.Status;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Tests for the capture records the hooks write and for <c>protostar status</c>, which reads them.</summary>
public sealed class SyncStatusTests : IDisposable
{
    private const string Registry = "https://registry.test";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "protostar-status-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private string RecordsPath => Path.Combine(_dir, "capture-records.jsonl");

    private static CaptureRecord Ok(CaptureKind kind, DateTimeOffset at) => new(at, kind, true, Registry, 1);

    private static CaptureRecord Failed(CaptureKind kind, DateTimeOffset at, string error = "the registry could not be reached") =>
        new(at, kind, false, Registry, 0, Reason: CaptureFailure.RegistryUnreachable, Error: error);

    // ── records file ─────────────────────────────────────────────────────────────

    [Fact]
    public void Records_round_trip_as_one_json_line_each_and_a_torn_line_is_skipped()
    {
        var at = DateTimeOffset.Parse("2026-11-20T10:00:00Z");
        CaptureRecords.Append(RecordsPath, Ok(CaptureKind.Skills, at));
        File.AppendAllText(RecordsPath, "{\"at\":\"2026-11-20T10:0");
        File.AppendAllText(RecordsPath, "\n");
        CaptureRecords.Append(RecordsPath, Failed(CaptureKind.Sessions, at.AddMinutes(1)));

        var lines = File.ReadAllLines(RecordsPath);
        var read = CaptureRecords.Read(RecordsPath);

        Assert.Equal(3, lines.Length);
        Assert.Contains("\"kind\":\"skills\"", lines[0]);
        Assert.DoesNotContain("\"error\"", lines[0]);
        Assert.Equal([CaptureKind.Skills, CaptureKind.Sessions], read.Select(r => r.Kind));
        Assert.Equal(CaptureFailure.RegistryUnreachable, read[1].Reason);
    }

    [Fact]
    public void A_full_file_is_rotated_once_and_both_generations_are_read()
    {
        Directory.CreateDirectory(_dir);
        var first = DateTimeOffset.Parse("2026-11-01T00:00:00Z");
        CaptureRecords.Append(RecordsPath, Ok(CaptureKind.Memory, first));
        File.AppendAllText(RecordsPath, new string(' ', (int)CaptureRecords.MaxBytes) + "\n");

        CaptureRecords.Append(RecordsPath, Ok(CaptureKind.Skills, first.AddDays(1)));
        CaptureRecords.Append(RecordsPath, Ok(CaptureKind.Skills, first.AddDays(2)));

        Assert.True(File.Exists(Path.Combine(_dir, "capture-records.1.jsonl")));
        Assert.True(new FileInfo(RecordsPath).Length < 1024);
        Assert.Equal([CaptureKind.Memory, CaptureKind.Skills, CaptureKind.Skills], CaptureRecords.Read(RecordsPath).Select(r => r.Kind));
    }

    [Fact]
    public void Reading_no_file_gives_no_records() => Assert.Empty(CaptureRecords.Read(RecordsPath));

    // ── what the hooks record ───────────────────────────────────────────────────

    [Fact]
    public void A_background_push_that_could_not_reach_the_registry_records_why()
    {
        var kept = new List<CaptureRecord>();

        CapturePresenter.RenderBackgroundPush(
            SessionSyncResult.Fail(SessionSyncFailure.RegistryUnreachable, null, new Uri(Registry + "/v1")), TextWriter.Null, _ => { }, kept.Add);

        var record = Assert.Single(kept);
        Assert.Equal((CaptureKind.Sessions, false, CaptureFailure.RegistryUnreachable, Registry), (record.Kind, record.Ok, record.Reason, record.Registry));
        Assert.StartsWith("session not backed up: the registry could not be reached", record.Error);
    }

    [Fact]
    public void A_push_that_only_skipped_a_throttled_session_records_nothing_and_an_upload_records_success()
    {
        var transcript = new LocalTranscript("claude-code", "s", TranscriptKind.Session, null, "/p/s.jsonl", null);
        SessionSyncResult Of(TranscriptSyncStatus status, long sent) =>
            new(SessionSyncFailure.None, null, new Uri(Registry), [new TranscriptSyncOutcome(transcript, status, sent, 0, false, null)]);

        Assert.Null(CapturePresenter.Record(Of(TranscriptSyncStatus.Skipped, 0), "x: y"));
        var uploaded = CapturePresenter.Record(Of(TranscriptSyncStatus.Uploaded, 120), "x: y");
        Assert.Equal((true, 1, 120L), (uploaded!.Ok, uploaded.Items, uploaded.Bytes));
    }

    [Fact]
    public void Skill_outcomes_are_recorded_and_a_stale_refusal_counts_as_a_failure()
    {
        CaptureResult Of(SkillPushStatus status) => new(CaptureAction.SkillBackedUp, "alpha", new SkillPushRunResult(
            SkillPushRunFailure.None, null, new Uri(Registry),
            [new SkillPushEntry(new DiscoveredSkill { Name = "alpha", Scope = SkillScope.Global, Path = "/s/alpha" },
                new SkillPushOutcome(status, 2, "Changed here and in the registry.", Remembered: true))]), null);
        var kept = new List<CaptureRecord>();

        CapturePresenter.Render("PostToolUse", Of(SkillPushStatus.Unchanged), TextWriter.Null, _ => { }, kept.Add);
        CapturePresenter.Render("PostToolUse", Of(SkillPushStatus.Stale), TextWriter.Null, _ => { }, kept.Add);
        CapturePresenter.Render("PostToolUse", new CaptureResult(CaptureAction.Ignored, null, null, "x"), TextWriter.Null, _ => { }, kept.Add);

        Assert.Equal([true, false], kept.Select(r => r.Ok));
        Assert.Equal(CaptureFailure.Refused, kept[1].Reason);
        Assert.Contains("Changed here and in the registry.", kept[1].Error);
    }

    [Fact]
    public void A_skill_push_the_user_ran_is_recorded_when_it_worked_and_not_when_it_did_not()
    {
        SkillPushRunResult Of(SkillPushStatus status) => new(
            SkillPushRunFailure.None, null, new Uri(Registry),
            [new SkillPushEntry(new DiscoveredSkill { Name = "alpha", Scope = SkillScope.Global, Path = "/s/alpha" }, new SkillPushOutcome(status, 1, null))]);
        var kept = new List<CaptureRecord>();

        CapturePresenter.RecordSettled(Of(SkillPushStatus.Created), kept.Add);
        CapturePresenter.RecordSettled(Of(SkillPushStatus.Stale), kept.Add);
        CapturePresenter.RecordSettled(new SkillPushRunResult(SkillPushRunFailure.RegistryUnreachable, null, new Uri(Registry), []), kept.Add);

        var record = Assert.Single(kept);
        Assert.True(record.Ok);
        Assert.Equal(CaptureKind.Skills, record.Kind);
        Assert.Equal("https://registry.test", record.Registry);
        Assert.Equal(record.At, SyncStatusService.Summarize(CaptureKind.Skills, kept).LastSuccessAt);
    }

    [Fact]
    public void A_memory_push_with_no_memory_records_nothing()
    {
        var none = new MemoryPushResult(SessionSyncFailure.None, null, new Uri(Registry), "m", [], []);
        var signedOut = MemoryPushResult.Fail(SessionSyncFailure.NotLoggedIn, null, new Uri(Registry));

        Assert.Null(CapturePresenter.Record(none, "x: y"));
        Assert.Equal(CaptureFailure.NotSignedIn, CapturePresenter.Record(signedOut, "x: y")!.Reason);
    }

    [Fact]
    public void A_background_backup_refused_by_a_registry_too_old_for_it_records_why()
    {
        var tooOld = "This registry is too old for memory backups. Update the registry.";
        var memory = MemoryPushResult.Fail(SessionSyncFailure.Incompatible, tooOld, new Uri(Registry));
        var sessions = SessionSyncResult.Fail(SessionSyncFailure.Incompatible, "This registry is too old for session backups. Update the registry.", new Uri(Registry));
        var skills = new CaptureResult(CaptureAction.SkillBackedUp, "alpha",
            SkillPushRunResult.Fail(SkillPushRunFailure.Incompatible, "This registry is too old for skill backups. Update the registry.", new Uri(Registry)), null);
        var kept = new List<CaptureRecord>();

        CapturePresenter.RenderBackgroundMemoryPush(memory, TextWriter.Null, _ => { }, kept.Add);
        CapturePresenter.RenderBackgroundPush(sessions, TextWriter.Null, _ => { }, kept.Add);
        CapturePresenter.Render("PostToolUse", skills, TextWriter.Null, _ => { }, kept.Add);

        Assert.All(kept, r => Assert.Equal(CaptureFailure.Incompatible, r.Reason));
        Assert.Contains(tooOld, kept[0].Error);
        Assert.Contains("too old for session backups", kept[1].Error);
        Assert.Contains("too old for skill backups", kept[2].Error);
    }

    // ── summarising ─────────────────────────────────────────────────────────────

    [Fact]
    public void Failures_are_counted_since_the_last_success_and_a_success_clears_them()
    {
        var t = DateTimeOffset.Parse("2026-11-20T10:00:00Z");
        var failing = SyncStatusService.Summarize(CaptureKind.Sessions,
            [Failed(CaptureKind.Sessions, t), Ok(CaptureKind.Sessions, t.AddMinutes(1)), Failed(CaptureKind.Sessions, t.AddMinutes(2)), Failed(CaptureKind.Sessions, t.AddMinutes(3), "last")]);
        var recovered = SyncStatusService.Summarize(CaptureKind.Sessions,
            [Failed(CaptureKind.Sessions, t), Ok(CaptureKind.Sessions, t.AddMinutes(1))]);

        Assert.Equal((true, 2, "last", t.AddMinutes(1)), (failing.Failing, failing.FailuresSinceSuccess, failing.LastError, failing.LastSuccessAt));
        Assert.False(recovered.Failing);
        Assert.Equal(t, recovered.LastFailureAt);
    }

    [Fact]
    public void The_newest_note_is_kept_beside_the_counts_and_neither_fails_nor_clears_anything()
    {
        var t = DateTimeOffset.Parse("2026-11-20T10:00:00Z");
        var noted = Ok(CaptureKind.Skills, t) with { Note = "backed up skill 'deploy' as v1 in project notes" };

        var status = SyncStatusService.Summarize(CaptureKind.Skills, [noted, Ok(CaptureKind.Skills, t.AddMinutes(1)), Failed(CaptureKind.Skills, t.AddMinutes(2))]);

        Assert.Equal((t, "backed up skill 'deploy' as v1 in project notes"), (status.LastNoteAt!.Value, status.LastNote));
        Assert.Equal((true, 1), (status.Failing, status.FailuresSinceSuccess));
    }

    [Fact]
    public void A_note_survives_the_records_file_round_trip()
    {
        var record = Ok(CaptureKind.Skills, DateTimeOffset.Parse("2026-11-20T10:00:00Z")) with { Note = "in project `notes`" };

        CaptureRecords.Append(RecordsPath, record);

        Assert.Equal(record, Assert.Single(CaptureRecords.Read(RecordsPath)));
        Assert.Contains("\"note\":\"in project `notes`\"", File.ReadAllText(RecordsPath));
    }

    // ── the service ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_healthy_machine_has_no_problems()
    {
        var at = DateTimeOffset.UtcNow;
        var sut = Service(records: [Ok(CaptureKind.Skills, at), Ok(CaptureKind.Sessions, at)]);

        var status = await sut.CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.Equal(SignInState.SignedIn, status.SignIn);
        Assert.Empty(status.Problems);
        Assert.Equal(at, status.Backups.Single(b => b.Kind == CaptureKind.Sessions).LastSuccessAt);
    }

    [Fact]
    public async Task Signed_out_is_answered_from_the_credential_store_without_asking_the_registry()
    {
        var signIn = new FakeSignIn();
        var sut = Service(signedIn: false, signIn: signIn);

        var status = await sut.CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.Equal(SignInState.SignedOut, status.SignIn);
        Assert.Equal(0, signIn.Calls);
        Assert.Contains(SyncProblem.NotSignedIn, status.Problems);
    }

    [Fact]
    public async Task Offline_never_asks_the_registry()
    {
        var signIn = new FakeSignIn();

        var status = await Service(signIn: signIn).CheckAsync(new SyncStatusRequest(Registry, null, true), CancellationToken.None);

        Assert.Equal(SignInState.NotChecked, status.SignIn);
        Assert.Equal(0, signIn.Calls);
        Assert.Empty(status.Problems);
    }

    [Fact]
    public async Task A_registry_that_does_not_answer_is_asked_once_more_for_longer_then_given_up_on()
    {
        // The probe is timed by a clock the test moves, not the wall clock a loaded runner stretches (#282).
        var time = new FakeTimeProvider();
        var signIn = new FakeSignIn { Hangs = true };
        var sut = Service(signIn: signIn, time: time);

        var checking = sut.CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        time.Advance(SyncStatusService.ProbeTimeout - TimeSpan.FromMilliseconds(1));
        Assert.False(checking.IsCompleted, "It gave up on the registry before the probe timeout.");

        // cli#385: a registry that does not answer may be waking up, so it is asked again, with longer to answer.
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(SpinWait.SpinUntil(() => signIn.Calls == 2, TimeSpan.FromSeconds(30)), "It did not ask the registry again.");
        time.Advance(SyncStatusService.WakeTimeout - TimeSpan.FromMilliseconds(1));
        Assert.False(checking.IsCompleted, "It gave up on a registry waking up before the longer wait.");

        time.Advance(TimeSpan.FromMilliseconds(1));
        // Bounded only so that a probe which never gives up fails the test rather than hanging it.
        var status = await checking.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(SignInState.Unreachable, status.SignIn);
        Assert.Equal(2, signIn.Calls);
        Assert.Contains(SyncProblem.RegistryUnreachable, status.Problems);
    }

    [Fact]
    public async Task A_registry_that_answers_once_awake_is_signed_in()
    {
        var time = new FakeTimeProvider();
        var signIn = new FakeSignIn { HangsFor = 1 };
        var sut = Service(signIn: signIn, time: time);

        var checking = sut.CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);
        time.Advance(SyncStatusService.ProbeTimeout);
        var status = await checking.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(SignInState.SignedIn, status.SignIn);
        Assert.Equal(2, signIn.Calls);
    }

    [Fact]
    public async Task A_registry_that_answers_the_probe_is_asked_once()
    {
        var signIn = new FakeSignIn();

        var status = await Service(signIn: signIn).CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.Equal(SignInState.SignedIn, status.SignIn);
        Assert.Equal(1, signIn.Calls);
    }

    [Fact]
    public async Task Missing_hooks_failing_backups_and_marked_sessions_are_problems()
    {
        var ledger = new FakeLedger([new FailedBackup("claude-code", "s1", "/p/s1.jsonl", DateTimeOffset.UtcNow)]);
        var sut = Service(hooks: HookChange.Unchanged, ledger: ledger, records: [Failed(CaptureKind.Memory, DateTimeOffset.UtcNow)]);

        var status = await sut.CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.True(status.HooksChosen);
        Assert.Equal([SyncProblem.HooksMissing, SyncProblem.MemoryFailing, SyncProblem.SessionsAwaitingRetry], status.Problems);
    }

    [Fact]
    public async Task A_background_setup_backup_shows_hooks_were_chosen()
    {
        var status = await Service(hooks: HookChange.Unchanged, records: [Ok(CaptureKind.Configuration, DateTimeOffset.UtcNow)])
            .CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.True(status.HooksChosen);
        Assert.Contains(SyncProblem.HooksMissing, status.Problems);
    }

    [Fact]
    public async Task A_setup_backup_a_command_ran_shows_as_backed_up_but_not_that_hooks_were_chosen()
    {
        // cli#307: status said "Setup: no backup recorded yet" seconds after setup backed it up.
        var at = DateTimeOffset.UtcNow;
        var status = await Service(hooks: HookChange.Unchanged, records: [Ok(CaptureKind.Configuration, at) with { FromCommand = true }])
            .CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.Equal(at, status.Backups.Single(b => b.Kind == CaptureKind.Configuration).LastSuccessAt);
        Assert.False(status.HooksChosen);
        Assert.Empty(status.Problems);
    }

    [Fact]
    public async Task Hooks_never_installed_here_are_offered_in_one_line_and_need_no_attention()
    {
        // A skill push the user ran writes a record too, so it is no sign that hooks were ever chosen.
        var status = await Service(hooks: HookChange.Unchanged, records: [Ok(CaptureKind.Skills, DateTimeOffset.UtcNow)])
            .CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.False(status.HooksChosen);
        Assert.Empty(status.Problems);
        Assert.False(SyncStatusPresenter.ToJson(status)["hooksChosen"]!.GetValue<bool>());
        var output = new StringWriter();
        var console = Spectre.Console.AnsiConsole.Create(new Spectre.Console.AnsiConsoleSettings
        {
            Ansi = Spectre.Console.AnsiSupport.No,
            ColorSystem = Spectre.Console.ColorSystemSupport.NoColors,
            Out = new Spectre.Console.AnsiConsoleOutput(output),
            Interactive = Spectre.Console.InteractionSupport.No,
        });
        console.Profile.Width = 1000;
        using (FlowConsole.Capture(console))
            Assert.Equal(0, SyncStatusPresenter.Render(status, json: false));

        var text = output.ToString();
        Assert.Contains("fake: not installed (optional: `protostar install-hooks` backs up as you work)", text);
        Assert.Contains("Nothing needs attention. Without capture hooks, this machine backs up when you run `protostar sync`.", text);
        Assert.DoesNotContain("Needs attention", text);
    }

    [Fact]
    public async Task After_a_pull_each_row_says_what_came_down_not_that_nothing_was_backed_up()
    {
        // cli#326: right after setup pulled everything, status said "Skills: no backup recorded yet", and testers read
        // that as nothing synced. A row now says what is here and came down, and what went up, each from its own record.
        var pulled = DateTimeOffset.UtcNow.AddMinutes(-2);
        var status = await Service(here: (_, kind) => kind switch
        {
            CaptureKind.Skills => new SyncedHere(5, 5, pulled),
            CaptureKind.Agents => new SyncedHere(2, 1, pulled),
            CaptureKind.Memory => new SyncedHere(0, 0, null),
            _ => null,
        }, records: [Ok(CaptureKind.Agents, DateTimeOffset.UtcNow)]).CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        var text = Rendered(status, 1000);

        Assert.Contains("Skills     5 skills in step with the registry; 5 came down 2 min ago", text);
        Assert.Contains("Agents     2 agents in step with the registry; 1 came down 2 min ago", text);
        Assert.Contains("; backed up from here just now", text);
        Assert.Contains("Memory     nothing here yet", text);
        Assert.Contains("Sessions   nothing backed up from here yet", text);
        Assert.DoesNotContain("no backup recorded", text);

        var skills = SyncStatusPresenter.ToJson(status)["backups"]!.AsArray().Single(b => b!["kind"]!.GetValue<string>() == "skills")!;
        Assert.Equal(5, skills["synced"]!.GetValue<int>());
        Assert.Equal(5, skills["cameDown"]!.GetValue<int>());
        Assert.Equal(pulled, skills["lastPulledAt"]!.GetValue<DateTimeOffset>());
        Assert.False(SyncStatusPresenter.ToJson(status)["backups"]!.AsArray().Single(b => b!["kind"]!.GetValue<string>() == "sessions")!.AsObject().ContainsKey("cameDown"));
    }

    [Fact]
    public async Task The_setup_row_says_when_another_machines_settings_were_applied_here_beside_its_backups()
    {
        // cli#329: a `configs pull` (or setup's offer) wrote another machine's settings here, and the Setup row said only
        // "nothing backed up from here yet".
        var applied = DateTimeOffset.UtcNow.AddMinutes(-2);
        string? harnessHome = "unset";
        var status = await Service(applied: (_, home) =>
        {
            harnessHome = home;
            return new ConfigApplied("old-laptop", "machine", applied);
        }).CheckAsync(new SyncStatusRequest(Registry, "/harness", true), CancellationToken.None);
        var backedUp = await Service(applied: (_, _) => new ConfigApplied("desk", "configuration", applied), records: [Ok(CaptureKind.Configuration, DateTimeOffset.UtcNow)])
            .CheckAsync(new SyncStatusRequest(Registry, null, true), CancellationToken.None);

        Assert.Equal("/harness", harnessHome);
        // Only setup is applied from another machine.
        Assert.All(status.Backups.Where(b => b.Kind != CaptureKind.Configuration), b => Assert.Null(b.Applied));
        Assert.Contains("Setup      old-laptop's settings applied here 2 min ago", Rendered(status, 1000));
        Assert.Contains("; nothing backed up from here yet", Rendered(status, 1000));
        Assert.Contains("Setup      the configuration desk applied here 2 min ago", Rendered(backedUp, 1000));
        Assert.Contains("; backed up from here just now", Rendered(backedUp, 1000));

        var setup = SyncStatusPresenter.ToJson(status)["backups"]!.AsArray().Single(b => b!["kind"]!.GetValue<string>() == "configuration")!;
        Assert.Equal("old-laptop", setup["appliedFrom"]!.GetValue<string>());
        Assert.Equal("machine", setup["appliedFromKind"]!.GetValue<string>());
        Assert.Equal(applied, setup["appliedAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal("configuration", SyncStatusPresenter.ToJson(backedUp)["backups"]!.AsArray()
            .Single(b => b!["kind"]!.GetValue<string>() == "configuration")!["appliedFromKind"]!.GetValue<string>());
    }

    [Fact]
    public async Task Without_an_apply_here_the_setup_row_says_what_it_did_and_the_json_has_no_applied_fields()
    {
        var never = await Service().CheckAsync(new SyncStatusRequest(Registry, null, true), CancellationToken.None);
        var backedUp = await Service(records: [Ok(CaptureKind.Configuration, DateTimeOffset.UtcNow)]).CheckAsync(new SyncStatusRequest(Registry, null, true), CancellationToken.None);

        Assert.Contains("Setup      nothing backed up from here yet", Rendered(never, 1000));
        Assert.Contains("Setup      backed up from here just now", Rendered(backedUp, 1000));
        Assert.DoesNotContain("applied here", Rendered(backedUp, 1000));
        var setup = SyncStatusPresenter.ToJson(never)["backups"]!.AsArray().Single(b => b!["kind"]!.GetValue<string>() == "configuration")!.AsObject();
        Assert.False(setup.ContainsKey("appliedFrom"));
        Assert.False(setup.ContainsKey("appliedAt"));
    }

    [Fact]
    public void Synced_here_counts_what_came_down_and_keeps_the_newest_pull()
    {
        var earlier = DateTimeOffset.Parse("2026-12-14T10:00:00Z");
        var later = earlier.AddMinutes(5);

        Assert.Equal(new SyncedHere(3, 2, later), SyncedHere.Of([earlier, null, later]));
        Assert.Equal(new SyncedHere(0, 0, null), SyncedHere.Of([]));
    }

    [Fact]
    public async Task On_a_narrow_terminal_a_hooks_path_is_shortened_from_its_start_never_split_mid_word()
    {
        // cli#326: at 80 columns status wrapped "/home/.claude" as "/h" over "ome/.claude".
        var path = "/srv/" + string.Join('/', Enumerable.Repeat("a-rather-long-folder", 6)) + "/settings.json";
        var status = await Service(settingsPath: path).CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        var text = Rendered(status, 60);

        var line = Assert.Single(text.Split('\n'), l => l.Contains("settings.json"));
        Assert.Contains("…/a-rather-long-folder/settings.json", line);
        Assert.True(line.TrimEnd().Length <= 60, line);
    }

    [Fact]
    public async Task Records_for_another_registry_are_ignored()
    {
        var other = Failed(CaptureKind.Skills, DateTimeOffset.UtcNow) with { Registry = "https://old.test" };

        var status = await Service(records: [other]).CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.Empty(status.Problems);
    }

    [Fact]
    public async Task The_json_has_the_contract_shape()
    {
        var sut = Service(records: [Failed(CaptureKind.Sessions, DateTimeOffset.UtcNow)], pendingBytes: 42);
        var status = await sut.CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        using var json = JsonDocument.Parse(SyncStatusPresenter.ToJson(status).ToJsonString());
        var root = json.RootElement;

        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("signedIn", root.GetProperty("signIn").GetProperty("state").GetString());
        Assert.Equal("sessionsFailing", root.GetProperty("problems")[0].GetString());
        Assert.Equal(42, root.GetProperty("pending").GetProperty("bytes").GetInt64());
        var sessions = root.GetProperty("backups").EnumerateArray().Single(b => b.GetProperty("kind").GetString() == "sessions");
        Assert.Equal("registryUnreachable", sessions.GetProperty("lastReason").GetString());
        Assert.False(sessions.TryGetProperty("lastSuccessAt", out _));
    }

    [Fact]
    public async Task A_credentials_file_that_cannot_be_read_is_reported_with_its_path_not_as_signed_out()
    {
        var signIn = new FakeSignIn();
        var status = await Service(signedIn: true, signIn, tokens: new FakeTokens(signedIn: true, unreadable: true))
            .CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.Equal(SignInState.Unreadable, status.SignIn);
        Assert.Contains(SyncProblem.SignInUnreadable, status.Problems);
        Assert.DoesNotContain(SyncProblem.NotSignedIn, status.Problems);
        Assert.Contains(UnreadablePath, status.SignInProblem);
        Assert.Contains("held by another process", status.SignInProblem);
        Assert.Equal(0, signIn.Calls);
        var json = SyncStatusPresenter.ToJson(status)["signIn"]!;
        Assert.Equal("unreadable", json["state"]!.GetValue<string>());
        Assert.Contains(UnreadablePath, json["problem"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_read_only_access_token_is_named_and_missing_hooks_or_old_failures_are_not_problems()
    {
        var info = new AccessTokenInfo { Name = "viewer", ReadOnly = true, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        var signIn = new FakeSignIn { Check = new SessionCheck(new Uri(Registry), null, SessionVerification.Verified, "dev") { FromEnvironment = true, Token = info } };

        var status = await Service(signedIn: false, signIn, HookChange.Unchanged, records: [Failed(CaptureKind.Skills, DateTimeOffset.UtcNow)], token: EnvironmentTokens.Set())
            .CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.Empty(status.Problems);
        var token = SyncStatusPresenter.ToJson(status)["signIn"]!["accessToken"]!;
        Assert.Equal("viewer", token["name"]!.GetValue<string>());
        Assert.True(token["readOnly"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_refused_access_token_is_a_problem_and_no_stored_sign_in_is_used_instead()
    {
        var signIn = new FakeSignIn { Check = new SessionCheck(new Uri(Registry), null, SessionVerification.Rejected, null) { FromEnvironment = true, Problem = "revoked" } };

        var status = await Service(signedIn: true, signIn, token: EnvironmentTokens.Set()).CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

        Assert.Equal([SyncProblem.SessionRejected], status.Problems);
        Assert.Equal("revoked", status.TokenProblem);
    }

    [Fact]
    public async Task Offline_an_access_token_is_reported_without_asking_the_registry()
    {
        var signIn = new FakeSignIn();

        var status = await Service(signedIn: false, signIn, token: EnvironmentTokens.Set()).CheckAsync(new SyncStatusRequest(Registry, null, Offline: true), CancellationToken.None);

        Assert.Equal((SignInState.NotChecked, true, 0), (status.SignIn, status.FromEnvironment, signIn.Calls));
    }

    // ── the cluster ──────────────────────────────────────────────────────────────

    private static readonly DateTimeOffset TakenOn = DateTimeOffset.Parse("2026-11-20T10:00:00Z");

    private static ClusterStanding Laptop(string? problem = null) => new(Guid.NewGuid(), "laptop", TakenOn, problem);

    private static Task<SyncStatus> Status(ClusterStanding? cluster, params CaptureRecord[] records) =>
        Service(records: records, cluster: cluster).CheckAsync(new SyncStatusRequest(Registry, null, false), CancellationToken.None);

    [Fact]
    public async Task A_deleted_cluster_is_one_problem_however_many_backups_failed_for_it()
    {
        var failed = Failed(CaptureKind.Agents, TakenOn.AddHours(1)) with { Reason = CaptureFailure.NoCluster };

        var status = await Status(Laptop("deleted"), failed, failed with { Kind = CaptureKind.Memory });

        Assert.Equal([SyncProblem.ClusterUnusable], status.Problems);
        Assert.Equal("deleted", SyncStatusPresenter.ToJson(status)["cluster"]!["problem"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_failure_from_before_the_cluster_was_taken_on_is_settled_but_a_sessions_is_not()
    {
        var before = TakenOn.AddHours(-1);

        var status = await Status(Laptop(), Failed(CaptureKind.Skills, before), Failed(CaptureKind.Sessions, before));

        Assert.Equal([SyncProblem.SessionsFailing], status.Problems);
    }

    [Fact]
    public async Task Back_to_everything_a_failure_for_want_of_the_cluster_is_settled()
    {
        var status = await Status(null, Failed(CaptureKind.Skills, TakenOn) with { Reason = CaptureFailure.NoCluster });

        Assert.Empty(status.Problems);
        Assert.False(SyncStatusPresenter.ToJson(status).ContainsKey("cluster"));
    }

    private static SyncStatusService Service(
        bool signedIn = true, FakeSignIn? signIn = null, HookChange hooks = HookChange.Removed, FakeLedger? ledger = null,
        IReadOnlyList<CaptureRecord>? records = null, long pendingBytes = 0, IEnvironmentToken? token = null, ClusterStanding? cluster = null,
        FakeTokens? tokens = null, TimeProvider? time = null, Func<Uri, CaptureKind, SyncedHere?>? here = null, string settingsPath = "/harness/settings.json",
        IRegistryStanding? standing = null, Func<Uri, string?, ConfigApplied?>? applied = null) =>
        new(tokens ?? new FakeTokens(signedIn), token ?? EnvironmentTokens.None, signIn ?? new FakeSignIn(), new FakeHooks(hooks, settingsPath), new FakeSessions(pendingBytes), ledger ?? new FakeLedger([]),
            new FakeClusterChoice { Standing = cluster }, () => records ?? [], time ?? TimeProvider.System, here, standing, applied);

    // cli#348: status is the one place that says how each kind here stands against the registry, and what levels it.
    private sealed class FakeStanding : IRegistryStanding
    {
        public int Asked { get; private set; }

        public Task<IReadOnlyList<KindStanding>> CompareAsync(string? registry, string? harnessHome, string start, CancellationToken cancellationToken)
        {
            Asked++;
            return Task.FromResult<IReadOnlyList<KindStanding>>(
            [
                new KindStanding(StandingKind.Skills, 5, 1, 0, 0),
                new KindStanding(StandingKind.Agents, 2, 0, 1, 0),
                new KindStanding(StandingKind.Memory, 10, 2, 3, 0),
                new KindStanding(StandingKind.Settings, 0, 1, 0, 0),
            ]);
        }
    }

    [Fact]
    public async Task Status_compares_each_kind_with_the_registry_once_signed_in_and_never_offline()
    {
        var standing = new FakeStanding();

        var online = await Service(standing: standing).CheckAsync(new SyncStatusRequest(Registry, null, false, "/work/acme-web"), CancellationToken.None);
        var offline = await Service(standing: standing).CheckAsync(new SyncStatusRequest(Registry, null, true, "/work/acme-web"), CancellationToken.None);
        var signedOut = await Service(signedIn: false, standing: standing).CheckAsync(new SyncStatusRequest(Registry, null, false, "/work/acme-web"), CancellationToken.None);

        Assert.Equal(4, online.Standing!.Count);
        Assert.Null(offline.Standing);
        Assert.Null(signedOut.Standing);
        Assert.Equal(1, standing.Asked);
        Assert.Empty(online.Problems);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Status_shows_here_against_the_registry_for_all_four_kinds_with_the_command_that_levels_each(bool styled)
    {
        var status = await Service(standing: new FakeStanding()).CheckAsync(new SyncStatusRequest(Registry, null, false, "/work/acme-web"), CancellationToken.None);

        var raw = Rendered(status, 80, styled);
        var text = System.Text.RegularExpressions.Regex.Replace(raw, "\u001b\\[[0-9;]*m", "").Replace("\r", "");

        Assert.Equal(styled, raw.Contains('\u001b'));
        Assert.Contains("Here and the registry\n", text);
        Assert.Matches(@"\n  Skills    5 in step, 1 ahead here\s+protostar skills push\n", text);
        Assert.Matches(@"\n  Agents    2 in step, 1 behind here\s+protostar agents pull\n", text);
        Assert.Matches(@"\n  Memory    10 in step, 2 ahead here, 3 behind here\s+protostar sync\n", text);
        Assert.Matches(@"\n  Settings  ahead here\s+protostar configs push\n", text);
        Assert.Contains("This machine is syncing.", text);
        // Said once: the rows above no longer repeat what is in step from the ledger.
        Assert.DoesNotContain("in step with the registry", text);
    }

    [Fact]
    public async Task Status_json_has_each_kind_with_its_counts_and_fix()
    {
        var status = await Service(standing: new FakeStanding()).CheckAsync(new SyncStatusRequest(Registry, null, false, "/work/acme-web"), CancellationToken.None);

        var memory = SyncStatusPresenter.ToJson(status)["standing"]!.AsArray().Single(k => k!["kind"]!.GetValue<string>() == "memory")!;

        Assert.Equal(10, memory["inStep"]!.GetValue<int>());
        Assert.Equal(3, memory["behind"]!.GetValue<int>());
        Assert.Equal("protostar sync", memory["fix"]!.GetValue<string>());
    }

    private static string Rendered(SyncStatus status, int width, bool styled = false)
    {
        var output = new StringWriter();
        var console = Spectre.Console.AnsiConsole.Create(new Spectre.Console.AnsiConsoleSettings
        {
            Ansi = styled ? Spectre.Console.AnsiSupport.Yes : Spectre.Console.AnsiSupport.No,
            ColorSystem = styled ? Spectre.Console.ColorSystemSupport.EightBit : Spectre.Console.ColorSystemSupport.NoColors,
            Out = new Spectre.Console.AnsiConsoleOutput(output),
            Interactive = Spectre.Console.InteractionSupport.No,
        });
        console.Profile.Width = width;
        using (FlowConsole.Capture(console))
            SyncStatusPresenter.Render(status, json: false);
        return output.ToString();
    }

    private static readonly string UnreadablePath = Path.Combine(Path.GetTempPath(), "held", "credentials.json");

    private sealed class FakeTokens(bool signedIn, bool unreadable = false) : ITokenStore
    {
        public bool Save(StoredToken token, bool replaceCorrupt = false) => true;

        public StoredToken? Load(Uri registry) =>
            unreadable ? throw new CredentialsUnreadableException(UnreadablePath, corrupt: false, new IOException("The file is held by another process."))
            : signedIn ? new StoredToken { Registry = registry.ToString(), AccessToken = "t", Login = "dev" } : null;

        public bool Delete(Uri registry) => true;
    }

    private sealed class FakeSignIn : ISignInService
    {
        public int Calls { get; private set; }

        public bool Hangs { get; init; }

        /// <summary>How many calls hang before one answers, as a registry waking up does.</summary>
        public int HangsFor { get; init; }

        /// <summary>What to answer instead of a verified session.</summary>
        public SessionCheck? Check { get; init; }

        public async Task<SessionCheck> CheckAsync(Uri registry, CancellationToken cancellationToken)
        {
            Calls++;
            if (Hangs || Calls <= HangsFor)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return Check ?? new SessionCheck(registry, null, SessionVerification.Verified, "dev");
        }

        public Task<SignInResult> SignInWithTokenAsync(Uri registry, string value, CancellationToken cancellationToken) => throw new NotSupportedException();


        public Task<SignInResult> SignInAsync(Uri registry, SignInOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    // A dry-run uninstall that would remove hooks means they are installed; Unchanged means they are not.
    private sealed class FakeHooks(HookChange change, string settingsPath = "/harness/settings.json") : IHookInstallService
    {
        public HookRunResult Install(HookInstallOptions opts, HarnessSelector? select = null) => throw new NotSupportedException();

        public HookRunResult Uninstall(HookInstallOptions opts, HarnessSelector? select = null)
        {
            Assert.True(opts.DryRun);
            return new HookRunResult(HookRunFailure.None, null,
                [new HookApplyResult(new FakeHarness(), new HookChangeSet(change, settingsPath, "x"), null)]);
        }
    }

    private sealed class FakeHarness : IHarness
    {
        public string Id => "fake";
        public string DisplayName => "Fake";

        public bool TryLocate(string? rootOverride, out HarnessLocation location)
        {
            location = new HarnessLocation("/harness", "/harness/settings.json");
            return true;
        }
    }

    private sealed class FakeSessions(long pendingBytes) : ISessionSyncService
    {
        public Task<SessionSyncResult> SyncAsync(SessionSyncRequest request, IProgress<SessionSyncProgress>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public SessionStatusResult Status(string? registry, string? harnessId, string? harnessHome) =>
            new(SessionSyncFailure.None, null, new Uri(Registry),
            [
                new TranscriptStatus(
                    new LocalTranscript("claude-code", "s", TranscriptKind.Session, null, "/p/s.jsonl", null),
                    100, 100 - pendingBytes, pendingBytes, false, null, DateTimeOffset.UtcNow),
            ]);

        public Task<SessionStatusResult> VerifyAsync(string? registry, string? harnessId, string? harnessHome, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SessionListResult> ListAsync(string? registry, string? harnessHome, TranscriptListQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeLedger(IReadOnlyList<FailedBackup> failed) : ISessionLedger
    {
        public SessionLedgerEntry? Get(Uri registry, string harness, string key) => null;

        public void Save(Uri registry, string harness, string key, SessionLedgerEntry entry)
        {
        }

        public IDisposable? TryLock(Uri registry, string harness, string key) => null;

        public void MarkFailed(Uri registry, FailedBackup backup)
        {
        }

        public IReadOnlyList<FailedBackup> FailedBackups(Uri registry) => failed;

        public void ClearFailed(Uri registry, string harness, string key, DateTimeOffset before)
        {
        }

        public void MarkEnded(Uri registry, string harness, string key)
        {
        }

        public bool IsMarkedEnded(Uri registry, string harness, string key) => false;

        public void ClearEnded(Uri registry, string harness, string key)
        {
        }
    }
}
