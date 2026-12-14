using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Mcp;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Setup;
using Protostar.Cli.Skills;
using Protostar.Cli.Sync;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Contract tests for <see cref="ISetupService"/> and <see cref="ISyncService"/>: every service they compose is faked, so
/// these check only how they order the steps, classify each one, and decide about the session backup.
/// </summary>
public sealed class SetupServiceTests
{
    private const string Registry = "https://registry.test";

    private readonly FakeSignIn _signIn = new();
    private readonly FakeHooks _hooks = new();
    private readonly FakePush _push = new();
    private readonly FakeSkills _skills = new();
    private readonly FakeSessions _sessions = new();
    private readonly FakeMemory _memory = new();
    private readonly FakeDefaultRegistry _defaultRegistry = new();
    private readonly FakeAgentPush _agentPush = new();
    private readonly FakeAgentPull _agentPull = new();
    private readonly FakeMcp _mcp = new();
    private readonly FakeClusterChoice _clusters = new();
    private readonly List<string> _calls = [];
    private readonly List<SetupStepResult> _reported = [];
    private bool _answer;
    private int _asked;

    public SetupServiceTests()
    {
        _signIn.Calls = _hooks.Calls = _push.Calls = _skills.Calls = _memory.Calls = _sessions.Calls = _agentPush.Calls = _agentPull.Calls = _mcp.Calls = _calls;
    }

    [Fact]
    public async Task A_first_run_signs_in_installs_hooks_pulls_skills_and_backs_up_with_yes()
    {
        _sessions.Pending(("s1", TranscriptKind.Session, null, 100));

        var result = await Run(yes: true);

        Assert.Equal(
            [SetupStep.SignIn, SetupStep.Hooks, SetupStep.Skills, SetupStep.Agents, SetupStep.Memory, SetupStep.Configuration, SetupStep.Mcp, SetupStep.Sessions],
            result.Steps.Select(s => s.Step));
        Assert.Equal(
            [SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Skipped, SetupOutcome.Done, SetupOutcome.Done],
            result.Steps.Select(s => s.Outcome));
        Assert.Equal(SetupSkip.NotAvailableYet, result.Steps[5].Skip);
        Assert.Equal(result.Steps, _reported);
        Assert.True(result.Succeeded);
        Assert.False(result.NothingChanged);
        Assert.Equal(0, _asked);
    }

    [Fact]
    public async Task Hooks_are_installed_before_skills_are_pulled()
    {
        await Run(yes: true);

        Assert.True(_calls.IndexOf("hooks") < _calls.IndexOf("pull"), string.Join(", ", _calls));
    }

    [Fact]
    public async Task This_machines_skills_are_pushed_before_the_registrys_are_pulled()
    {
        await Run(yes: true);

        Assert.True(_calls.IndexOf("push") < _calls.IndexOf("pull"), string.Join(", ", _calls));
        var request = Assert.Single(_push.Requests);
        Assert.Empty(request.Names);
        Assert.False(request.Force);
        Assert.False(request.FromHook);
        Assert.Equal("/harness", request.HarnessHome);
    }

    [Fact]
    public async Task A_pushed_skill_alone_makes_the_skills_step_done()
    {
        _push.Status = SkillPushStatus.Created;
        _skills.Status = SkillPullStatus.UpToDate;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Done, result.Steps[2].Outcome);
        Assert.Equal(SkillPushStatus.Created, Assert.Single(result.Steps[2].SkillPush!.Entries).Outcome.Status);
    }

    [Fact]
    public async Task A_push_refused_as_stale_needs_a_decision_and_does_not_fail_setup()
    {
        _signIn.Verification = SessionVerification.Verified;
        _hooks.Change = HookChange.Unchanged;
        _push.Status = SkillPushStatus.Stale;
        _skills.Status = SkillPullStatus.ChangedBoth;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.NeedsDecision, result.Steps[2].Outcome);
        Assert.Equal(SkillPushStatus.Stale, Assert.Single(result.Steps[2].SkillPush!.Entries).Outcome.Status);
        Assert.Equal("greet", Assert.Single(result.Steps[2].SkillDecisions).Name);
        Assert.True(result.Succeeded);
        Assert.False(result.NothingChanged);
        Assert.Equal(1, result.SkillDecisions);
    }

    [Theory]
    [InlineData(nameof(SkillPullStatus.ChangedBoth))]
    [InlineData(nameof(SkillPullStatus.RemovedInRegistry))]
    [InlineData(nameof(SkillPullStatus.LocalChanges))]
    [InlineData(nameof(SkillPullStatus.Conflict))]
    public async Task A_skill_only_the_user_can_settle_makes_the_step_need_a_decision_without_failing(string status)
    {
        _skills.Status = Enum.Parse<SkillPullStatus>(status);

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.NeedsDecision, result.Steps[2].Outcome);
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.SkillDecisions);
    }

    [Fact]
    public async Task A_dismissed_copy_of_a_removed_skill_is_not_a_decision()
    {
        _skills.Status = SkillPullStatus.RemovedInRegistry;
        _skills.Dismissed = true;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.AlreadyDone, result.Steps[2].Outcome);
        Assert.Empty(result.Steps[2].SkillDecisions);
        Assert.Equal(0, result.SkillDecisions);
    }

    [Fact]
    public async Task A_decision_outranks_skills_installed_in_the_same_run_and_every_one_is_counted()
    {
        _skills.Status = SkillPullStatus.Installed;
        _skills.Others.AddRange([SkillPullStatus.ChangedBoth, SkillPullStatus.UpToDate, SkillPullStatus.RemovedInRegistry]);

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.NeedsDecision, result.Steps[2].Outcome);
        Assert.Equal(["other0", "other2"], result.Steps[2].SkillDecisions.Select(e => e.Name));
        Assert.Equal(2, result.SkillDecisions);
    }

    [Fact]
    public async Task A_skill_that_failed_to_pull_fails_the_step_even_beside_a_decision()
    {
        _skills.Status = SkillPullStatus.Failed;
        _skills.Others.Add(SkillPullStatus.ChangedBoth);

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[2].Outcome);
        Assert.False(result.Succeeded);
        Assert.Equal(1, result.SkillDecisions);
    }

    [Fact]
    public async Task A_push_that_could_not_run_fails_the_skills_step_but_the_pull_still_runs()
    {
        _push.Failure = SkillPushRunFailure.RegistryUnreachable;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[2].Outcome);
        Assert.Contains("pull", _calls);
        Assert.NotNull(result.Steps[2].Skills);
    }

    [Fact]
    public async Task A_second_run_reports_every_step_already_done_and_changes_nothing()
    {
        _signIn.Verification = SessionVerification.Verified;
        _hooks.Change = HookChange.Unchanged;
        _push.Status = SkillPushStatus.Unchanged;
        _skills.Status = SkillPullStatus.UpToDate;
        _agentPull.Status = AgentPullStatus.UpToDate;
        _memory.Written = 0;
        _mcp.Outcome = McpRegistrationOutcome.AlreadyRegistered;
        _sessions.Pending(("s1", TranscriptKind.Session, null, 0));

        var result = await Run(yes: true);

        Assert.All(result.Steps.Where(s => s.Step != SetupStep.Configuration), s => Assert.Equal(SetupOutcome.AlreadyDone, s.Outcome));
        Assert.True(result.NothingChanged);
        Assert.DoesNotContain("sign-in", _calls);
        Assert.DoesNotContain("sync", _calls);
    }

    [Fact]
    public async Task An_existing_session_still_makes_the_registry_the_default()
    {
        _signIn.Verification = SessionVerification.Verified;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.AlreadyDone, result.Steps[0].Outcome);
        Assert.Equal([new Uri(Registry)], _defaultRegistry.Saved);
    }

    [Fact]
    public async Task An_existing_session_fails_sign_in_when_the_default_cannot_be_saved()
    {
        _signIn.Verification = SessionVerification.Verified;
        _defaultRegistry.Fails = true;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[0].Outcome);
        Assert.Equal(SignInFailure.SaveFailed, result.Steps[0].SignIn!.Failure);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task An_unreachable_registry_fails_sign_in_without_a_browser_and_skips_what_needs_it()
    {
        _signIn.Verification = SessionVerification.Unreachable;
        _sessions.Pending(("s1", TranscriptKind.Session, null, 100));

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[0].Outcome);
        Assert.DoesNotContain("sign-in", _calls);
        Assert.Equal(SetupOutcome.Done, result.Steps[1].Outcome);
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.RegistryUnreachable), (result.Steps[2].Outcome, result.Steps[2].Skip));
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.RegistryUnreachable), (result.Steps[4].Outcome, result.Steps[4].Skip));
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.RegistryUnreachable), (result.Steps[7].Outcome, result.Steps[7].Skip));
        Assert.DoesNotContain("memories pull", _calls);
        Assert.DoesNotContain("pull", _calls);
        Assert.DoesNotContain("push", _calls);
        Assert.DoesNotContain("sync", _calls);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task A_rejected_session_signs_in_again_with_the_requested_provider()
    {
        _signIn.Verification = SessionVerification.Rejected;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Done, result.Steps[0].Outcome);
        Assert.Equal("dev", _signIn.Options!.Provider);
        Assert.True(_signIn.Options.NoBrowser);
    }

    [Fact]
    public async Task A_failed_sign_in_fails_the_run()
    {
        _signIn.Failure = SignInFailure.TimedOut;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[0].Outcome);
        Assert.Equal(SetupSkip.NotSignedIn, result.Steps[2].Skip);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task A_sign_in_that_could_not_reach_the_registry_skips_what_needs_it_for_that_reason()
    {
        _signIn.Failure = SignInFailure.RegistryUnreachable;
        _sessions.Pending(("s1", TranscriptKind.Session, null, 100));

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[0].Outcome);
        Assert.Equal(SetupSkip.RegistryUnreachable, result.Steps[2].Skip);
        Assert.Equal(SetupSkip.RegistryUnreachable, result.Steps[7].Skip);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Without_yes_or_a_terminal_the_backup_is_skipped_and_nobody_is_asked()
    {
        _sessions.Pending(("s1", TranscriptKind.Session, null, 100));

        var result = await Run(yes: false, canAsk: false);

        var sessions = result.Steps[7];
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.NoTerminal), (sessions.Outcome, sessions.Skip));
        Assert.Equal(0, _asked);
        Assert.DoesNotContain("sync", _calls);
        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task On_a_terminal_the_backup_waits_for_an_answer(bool answer)
    {
        var (outcome, skip) = answer ? (SetupOutcome.Done, SetupSkip.None) : (SetupOutcome.Skipped, SetupSkip.Declined);
        _sessions.Pending(("s1", TranscriptKind.Session, null, 100));
        _answer = answer;

        var result = await Run(yes: false, canAsk: true);

        Assert.Equal(1, _asked);
        Assert.Equal((outcome, skip), (result.Steps[7].Outcome, result.Steps[7].Skip));
        Assert.Equal(answer, _calls.Contains("sync"));
    }

    [Fact]
    public async Task The_backlog_counts_a_subagent_under_its_session()
    {
        _sessions.Pending(
            ("s1", TranscriptKind.Session, null, 100),
            ("s1.agent-a", TranscriptKind.Subagent, "s1", 20),
            ("s2.agent-b", TranscriptKind.Subagent, "s2", 5),
            ("s3", TranscriptKind.Session, null, 0));

        var result = await Run(yes: false, canAsk: false);

        Assert.Equal(new SessionBacklog(2, 3, 125), result.Steps[7].Backlog);
    }

    [Fact]
    public async Task An_unfinished_backup_fails_the_step()
    {
        _sessions.Pending(("s1", TranscriptKind.Session, null, 100));
        _sessions.SyncStatus = TranscriptSyncStatus.Failed;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[7].Outcome);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task No_harness_skips_hooks_skills_and_memory_and_setup_does_not_succeed()
    {
        _hooks.NoHarness = true;
        _skills.Failure = SkillPullRunFailure.NoHarness;
        _memory.NoHarness = true;

        var result = await Run(yes: true);

        Assert.Equal((SetupOutcome.Skipped, SetupSkip.NoHarness), (result.Steps[1].Outcome, result.Steps[1].Skip));
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.NoHarness), (result.Steps[2].Outcome, result.Steps[2].Skip));
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.NoHarness), (result.Steps[4].Outcome, result.Steps[4].Skip));
        Assert.Equal(1, SetupPresenter.Render(result));
        Assert.DoesNotContain("capture hooks", StepText(SetupStep.Sessions, summaryFollows: false));
    }

    [Fact]
    public async Task With_hooks_installed_the_sessions_step_says_they_carry_on()
    {
        await Run(yes: true);

        Assert.Contains("The capture hooks back up new activity from here on.", StepText(SetupStep.Sessions, summaryFollows: false));
    }

    [Fact]
    public async Task Memory_is_pulled_after_hooks_and_skills_with_the_harness_home()
    {
        await Run(yes: true);

        Assert.True(_calls.IndexOf("hooks") < _calls.IndexOf("memories pull"), string.Join(", ", _calls));
        Assert.True(_calls.IndexOf("pull") < _calls.IndexOf("memories pull"), string.Join(", ", _calls));
        Assert.Equal("/harness", Assert.Single(_memory.Requests).HarnessHome);
    }

    [Fact]
    public async Task A_memory_conflict_the_pull_left_needs_a_decision_without_failing_setup()
    {
        _memory.Written = 0;
        _memory.Kept = true;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.NeedsDecision, result.Steps[4].Outcome);
        Assert.Equal("notes.from-laptop.md", Assert.Single(result.Steps[4].MemoryDecisions).Copy);
        Assert.Equal(1, result.MemoryDecisions);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task Memory_is_pushed_before_it_is_pulled_and_an_upload_alone_makes_the_step_done()
    {
        _memory.Written = 0;
        _memory.Uploaded = 2;

        var result = await Run(yes: true);

        Assert.True(_calls.IndexOf("memories push") < _calls.IndexOf("memories pull"), string.Join(", ", _calls));
        Assert.Equal(SetupOutcome.Done, result.Steps[4].Outcome);
    }

    [Fact]
    public async Task A_memory_push_that_could_not_run_fails_the_step_but_the_pull_still_runs()
    {
        _memory.PushFailure = SessionSyncFailure.RegistryUnreachable;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[4].Outcome);
        Assert.Contains("memories pull", _calls);
    }

    [Theory]
    [InlineData(nameof(McpRegistrationOutcome.Registered), nameof(SetupOutcome.Done), nameof(SetupSkip.None))]
    [InlineData(nameof(McpRegistrationOutcome.AlreadyRegistered), nameof(SetupOutcome.AlreadyDone), nameof(SetupSkip.None))]
    [InlineData(nameof(McpRegistrationOutcome.NoClaudeCommand), nameof(SetupOutcome.Skipped), nameof(SetupSkip.NoClaudeCommand))]
    [InlineData(nameof(McpRegistrationOutcome.Failed), nameof(SetupOutcome.Failed), nameof(SetupSkip.None))]
    public async Task The_mcp_step_reports_the_registration(string registration, string expectedOutcome, string expectedSkip)
    {
        _mcp.Outcome = Enum.Parse<McpRegistrationOutcome>(registration);
        var (outcome, skip) = (Enum.Parse<SetupOutcome>(expectedOutcome), Enum.Parse<SetupSkip>(expectedSkip));

        var result = await Run(yes: true);

        var step = Assert.Single(result.Steps, s => s.Step == SetupStep.Mcp);
        Assert.Equal((outcome, skip), (step.Outcome, step.Skip));
        Assert.Equal("/harness", _mcp.HarnessHome);
    }

    [Fact]
    public async Task The_mcp_server_is_registered_even_when_the_registry_is_down()
    {
        _signIn.Verification = SessionVerification.Unreachable;

        await Run(yes: true);

        Assert.Contains("mcp", _calls);
    }

    [Fact]
    public async Task A_memory_pull_that_failed_for_a_folder_fails_the_step()
    {
        _memory.Error = "Could not write MEMORY.md";

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[4].Outcome);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Agents_personal_and_the_folders_projects_are_pushed_then_pulled_after_skills_and_never_forced()
    {
        await Run(yes: true, projectStart: "/src/demo-app");

        Assert.True(_calls.IndexOf("pull") < _calls.IndexOf("agents push"), string.Join(", ", _calls));
        Assert.True(_calls.IndexOf("agents push") < _calls.IndexOf("agents pull"), string.Join(", ", _calls));
        var push = Assert.Single(_agentPush.Requests);
        Assert.Equal("/src/demo-app", push.ProjectStart);
        Assert.False(push.Force);
        Assert.False(push.FromHook);
        var pull = Assert.Single(_agentPull.Requests);
        Assert.Equal("/src/demo-app", pull.ProjectStart);
        Assert.Empty(pull.Names);
        Assert.False(pull.Force);
        Assert.Equal("/harness", pull.HarnessHome);
    }

    [Theory]
    [InlineData(nameof(AgentPullStatus.ChangedBoth))]
    [InlineData(nameof(AgentPullStatus.RemovedInRegistry))]
    [InlineData(nameof(AgentPullStatus.LocalChanges))]
    [InlineData(nameof(AgentPullStatus.Conflict))]
    public async Task An_agent_only_the_user_can_settle_makes_the_agents_step_need_a_decision_without_failing(string status)
    {
        _agentPull.Status = Enum.Parse<AgentPullStatus>(status);

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.NeedsDecision, result.Steps[3].Outcome);
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.AgentDecisions);
        Assert.Equal(0, result.SkillDecisions);
    }

    [Fact]
    public async Task A_registry_without_agent_downloads_skips_the_agents_step_and_does_not_fail_setup()
    {
        _agentPull.Failure = AgentPullRunFailure.RegistryTooOld;

        var result = await Run(yes: true);

        Assert.Equal((SetupOutcome.Skipped, SetupSkip.RegistryTooOld), (result.Steps[3].Outcome, result.Steps[3].Skip));
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task An_agent_that_failed_to_pull_fails_the_agents_step()
    {
        _agentPull.Status = AgentPullStatus.Failed;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Failed, result.Steps[3].Outcome);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task The_agents_step_is_skipped_without_sign_in()
    {
        _signIn.Verification = SessionVerification.Unreachable;

        var result = await Run(yes: true);

        Assert.Equal((SetupOutcome.Skipped, SetupSkip.RegistryUnreachable), (result.Steps[3].Outcome, result.Steps[3].Skip));
        Assert.DoesNotContain("agents push", _calls);
    }

    [Fact]
    public async Task An_invalid_registry_stops_before_any_step()
    {
        var service = new SetupService(_signIn, _hooks, Steps(), _sessions, _defaultRegistry, _mcp, _clusters);
        var request = new SetupRequest("not a url", null, new SignInOptions(null, false, TimeSpan.FromMinutes(5)), true, false, null);

        var result = await service.RunAsync(request, Interaction(), CancellationToken.None);

        Assert.NotNull(result.InvalidRegistry);
        Assert.Empty(result.Steps);
        Assert.Empty(_calls);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task A_cluster_that_cannot_be_used_fails_its_step_and_syncs_nothing_but_still_backs_up_sessions()
    {
        _clusters.Problem = new ClusterProblem(SessionSyncFailure.NoCluster, "The cluster laptop was deleted.", [("protostar sync --all", "goes back to everything")]);

        var result = await Run(yes: true);

        Assert.False(result.Succeeded);
        Assert.Equal("Cluster: failed. The cluster laptop was deleted. Skills, agents and memory were not synced.\n    `protostar sync --all`  goes back to everything",
            StepText(SetupStep.Cluster, summaryFollows: false));
        Assert.Equal(
            [(SetupStep.Skills, SetupSkip.NoCluster), (SetupStep.Agents, SetupSkip.NoCluster), (SetupStep.Memory, SetupSkip.NoCluster)],
            result.Steps.Where(s => s.Skip == SetupSkip.NoCluster).Select(s => (s.Step, s.Skip)));
        Assert.DoesNotContain(_calls, c => c.StartsWith("skills", StringComparison.Ordinal) || c.StartsWith("agents", StringComparison.Ordinal) || c.StartsWith("memory", StringComparison.Ordinal));
        Assert.Equal(SetupSkip.None, result.Steps.Single(s => s.Step == SetupStep.Sessions).Skip);
    }

    [Fact]
    public async Task Setup_says_which_cluster_it_kept_to_after_syncing()
    {
        _clusters.Report = new ClusterReport("laptop") { NotInIt = [new ClusterItem(ClusterItemKind.Skill, "fresh")] };

        var result = await Run(yes: true);

        Assert.Equal([SetupStep.Memory, SetupStep.Cluster], result.Steps.Skip(4).Take(2).Select(s => s.Step));
        Assert.Contains("keep to the cluster laptop", StepText(SetupStep.Cluster, summaryFollows: false));
        Assert.Contains("`protostar clusters add laptop skill:fresh`", StepText(SetupStep.Cluster, summaryFollows: false));
    }

    // ── protostar sync: the same steps, without sign-in, hooks, MCP or sessions ───────

    [Fact]
    public async Task Sync_without_a_session_stops_before_any_step_and_never_signs_in()
    {
        var result = await Sync();

        Assert.Equal(SyncStop.NotSignedIn, result.Stop);
        Assert.Empty(result.Steps);
        Assert.Equal(["check"], _calls);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Sync_with_a_read_only_access_token_pulls_pushes_nothing_and_says_so_once()
    {
        _signIn.Verification = SessionVerification.Verified;
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };

        var result = await Sync();

        Assert.Equal(["check", "pull", "agents pull", "memories pull"], _calls);
        Assert.True(result.Succeeded);
        var summary = string.Join('\n', SyncPresenter.Summary(result));
        Assert.Equal(2, summary.Split("read-only").Length);
        Assert.DoesNotContain("level with the registry", summary);
    }

    [Fact]
    public async Task A_quiet_sync_with_a_read_only_access_token_reads_as_success()
    {
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };

        var summary = await QuietSummary();

        Assert.Equal(
            "Nothing to do. This machine has everything the registry has for it (https://registry.test).\n" +
            "Nothing was uploaded, because the access token in use is read-only.", summary);
        Assert.Equal("Skills: already done. Nothing to pull.", StepText(SetupStep.Skills, summaryFollows: true));
        Assert.Equal("Agents: already done. Nothing to pull.", StepText(SetupStep.Agents, summaryFollows: true));
        Assert.Equal("Memory: already done. Nothing to pull.", StepText(SetupStep.Memory, summaryFollows: true));
    }

    [Fact]
    public async Task Sync_with_a_read_only_access_token_never_advises_a_push()
    {
        _signIn.Verification = SessionVerification.Verified;
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };
        _skills.Status = SkillPullStatus.ChangedBoth;
        _agentPull.Status = AgentPullStatus.ChangedBoth;

        var summary = string.Join('\n', SyncPresenter.Summary(await Sync()));

        Assert.Contains("skills pull", summary);
        Assert.Contains("agents pull", summary);
        Assert.DoesNotContain("push", summary);
    }

    [Fact]
    public async Task Sync_with_a_read_only_access_token_keeps_local_edits_without_a_decision_and_exits_0()
    {
        _signIn.Verification = SessionVerification.Verified;
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };
        _skills.Status = SkillPullStatus.LocalChanges;
        _agentPull.Status = AgentPullStatus.LocalChanges;

        var result = await Sync();
        var summary = Spectre.Console.Markup.Remove(string.Join('\n', SyncPresenter.Summary(result)));

        Assert.True(result.Succeeded);
        Assert.All(result.Steps, s => Assert.Equal(0, s.Decisions));
        Assert.Contains("Kept here: skill ", summary);
        Assert.Contains(", agent ", summary);
        Assert.DoesNotContain("decision", summary);
        Assert.Equal(0, SyncPresenter.Render(result, new ClusterPick()));
    }

    [Fact]
    public async Task A_local_edit_the_push_could_have_sent_is_still_a_decision()
    {
        _signIn.Verification = SessionVerification.Verified;
        _skills.Status = SkillPullStatus.LocalChanges;

        var result = await Sync();

        Assert.False(result.Succeeded);
        Assert.Single(result.Steps.Single(s => s.Step == SetupStep.Skills).SkillDecisions);
        Assert.Empty(result.Steps.Single(s => s.Step == SetupStep.Skills).KeptSkills);
    }

    [Fact]
    public async Task Sync_json_names_each_step_and_what_a_read_only_sync_kept()
    {
        _signIn.Verification = SessionVerification.Verified;
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };
        _skills.Status = SkillPullStatus.LocalChanges;

        var json = SyncJson.Object(await Sync(), new HarnessCatalog([]));

        Assert.True(json["ok"]!.GetValue<bool>());
        Assert.True(json["pullOnly"]!.GetValue<bool>());
        Assert.Equal(["skills", "agents", "memory"], json["steps"]!.AsArray().Select(s => s!["step"]!.GetValue<string>()));
        Assert.All(json["steps"]!.AsArray(), s => Assert.Null(s!["pushed"]));
        Assert.Equal("localChanges", Assert.Single(json["kept"]!.AsArray())!["result"]!.GetValue<string>());
        Assert.Empty(json["decisions"]!.AsArray());
    }

    [Fact]
    public async Task Sync_json_lists_a_decision_and_the_push_records()
    {
        _signIn.Verification = SessionVerification.Verified;
        _skills.Status = SkillPullStatus.ChangedBoth;

        var json = SyncJson.Object(await Sync(), new HarnessCatalog([]));

        Assert.False(json["ok"]!.GetValue<bool>());
        Assert.Null(json["pullOnly"]);
        Assert.NotNull(json["steps"]![0]!["pushed"]);
        var decision = Assert.Single(json["decisions"]!.AsArray())!;
        Assert.Equal(("skill", "changedBoth"), (decision["type"]!.GetValue<string>(), decision["result"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Sync_with_no_harness_stops_before_any_step_and_exits_1()
    {
        _signIn.Verification = SessionVerification.Verified;
        _harnesses = [];

        var result = await Sync();

        Assert.Equal(SyncStop.NoHarness, result.Stop);
        Assert.Equal(["check"], _calls);
        Assert.Equal(1, SyncPresenter.Render(result, new ClusterPick()));
    }

    [Fact]
    public async Task Sync_with_a_refused_access_token_gives_its_reason()
    {
        _signIn.Verification = SessionVerification.Rejected;
        _signIn.Problem = "The registry refused the access token.";

        var result = await Sync();

        Assert.Equal((SyncStop.NotSignedIn, "The registry refused the access token."), (result.Stop, result.Detail));
        Assert.Equal(["check"], _calls);
    }

    [Fact]
    public async Task Setup_with_a_refused_access_token_fails_without_opening_a_browser()
    {
        _signIn.Verification = SessionVerification.Rejected;
        _signIn.Problem = "The registry refused the access token.";

        var result = await Run(yes: true);

        Assert.DoesNotContain("sign-in", _calls);
        Assert.Equal(SetupOutcome.Failed, result.Steps[0].Outcome);
    }

    [Fact]
    public async Task Setup_with_a_read_only_access_token_pulls_and_backs_nothing_up()
    {
        _signIn.Verification = SessionVerification.Verified;
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };
        _sessions.Pending(("s", TranscriptKind.Session, null, 10));

        var result = await Run(yes: true);

        Assert.DoesNotContain(_calls, c => c.Contains("push"));
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.ReadOnlyToken), (result.Steps[^1].Outcome, result.Steps[^1].Skip));
        var (clean, lines) = SetupPresenter.Closing(result);
        Assert.True(clean);
        Assert.Contains("set up.", lines[0]);
        Assert.Contains("Its token is read-only, so nothing is backed up.", lines);
        Assert.Contains("read-only, so nothing is backed up from here. 1 session", StepText(SetupStep.Sessions, summaryFollows: false));
    }

    [Fact]
    public async Task Setup_with_a_read_only_access_token_and_no_sessions_does_not_promise_a_backup()
    {
        _signIn.Verification = SessionVerification.Verified;
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };

        await Run(yes: true);

        Assert.DoesNotContain("back up new activity", StepText(SetupStep.Sessions, summaryFollows: false));
    }

    [Fact]
    public async Task Sync_against_an_unreachable_registry_says_so()
    {
        _signIn.Verification = SessionVerification.Unreachable;

        var result = await Sync();

        Assert.Equal(SyncStop.RegistryUnreachable, result.Stop);
        Assert.Equal(["check"], _calls);
    }

    [Fact]
    public async Task Sync_pushes_then_pulls_skills_agents_and_memory_and_nothing_else()
    {
        _signIn.Verification = SessionVerification.Verified;

        var result = await Sync(projectStart: "/src/demo-app");

        Assert.Equal(["check", "push", "pull", "agents push", "agents pull", "memories push", "memories pull"], _calls);
        Assert.Equal([SetupStep.Skills, SetupStep.Agents, SetupStep.Memory], result.Steps.Select(s => s.Step));
        Assert.Equal(result.Steps, _reported);
        Assert.Equal("/src/demo-app", Assert.Single(_push.Requests).ProjectStart);
        Assert.Empty(_defaultRegistry.Saved);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task Sync_runs_every_step_when_one_fails_and_does_not_succeed()
    {
        _signIn.Verification = SessionVerification.Verified;
        _push.Failure = SkillPushRunFailure.RegistryUnreachable;

        var result = await Sync();

        Assert.Equal(SetupOutcome.Failed, result.Steps[0].Outcome);
        Assert.Contains("memories pull", _calls);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Sync_with_a_decision_open_does_not_succeed()
    {
        _signIn.Verification = SessionVerification.Verified;
        _skills.Status = SkillPullStatus.ChangedBoth;

        var result = await Sync();

        Assert.Equal(SetupOutcome.NeedsDecision, result.Steps[0].Outcome);
        Assert.Equal(SetupOutcome.Done, result.Steps[1].Outcome);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Setup_and_sync_both_hand_the_working_folder_to_the_memory_push_and_pull()
    {
        _signIn.Verification = SessionVerification.Verified;

        await Sync(projectStart: "/src/demo-app");
        await Run(yes: true, projectStart: "/src/demo-app");

        Assert.Equal(["/src/demo-app", "/src/demo-app"], _memory.PushRequests.Select(r => r.Start));
        Assert.Equal(["/src/demo-app", "/src/demo-app"], _memory.Requests.Select(r => r.Start));
        Assert.All(_memory.Requests, r => Assert.Empty(r.Scan));
    }

    [Fact]
    public async Task Sync_with_nothing_to_do_says_level()
    {
        var summary = await QuietSummary();

        Assert.Contains("Nothing to do", summary);
        Assert.Contains("level with the registry", summary);
    }

    [Fact]
    public async Task A_skipped_memory_folder_is_named_with_its_reason_and_level_is_not_claimed()
    {
        _memory.Skipped.Add(new SkippedMemoryFolder("-src-lost", "No transcript records the folder it belongs to."));

        var summary = await QuietSummary();

        Assert.Contains("-src-lost: No transcript records the folder it belongs to.", summary);
        AssertNotLevel(summary);
        Assert.True((await Sync()).Succeeded);
    }

    [Fact]
    public async Task A_worktree_memory_folder_that_shares_its_checkouts_is_not_named_and_level_is_still_claimed()
    {
        _memory.Skipped.Add(new SkippedMemoryFolder("-src-repo-wt", "/src/repo shares one memory folder; it is backed up from -src-repo.") { Shared = true });

        var summary = await QuietSummary();

        Assert.DoesNotContain("-src-repo-wt", summary);
        Assert.Contains("level with the registry", summary);
        Assert.DoesNotContain("-src-repo-wt", StepText(SetupStep.Memory, summaryFollows: false));
    }

    [Fact]
    public async Task Registry_memory_with_no_checkout_here_is_named_and_level_is_not_claimed()
    {
        _memory.NotHere.Add(new MemoryPullAbsent(Guid.NewGuid(), "other-app", 3));

        var summary = await QuietSummary();

        Assert.Contains("other-app", summary);
        AssertNotLevel(summary);
        Assert.True((await Sync()).Succeeded);
    }

    [Fact]
    public async Task A_skill_left_for_another_projects_checkout_is_counted_and_level_is_not_claimed()
    {
        _skills.Others.Add(SkillPullStatus.OtherProject);

        var summary = await QuietSummary();

        Assert.Contains("1 skill of other projects", summary);
        AssertNotLevel(summary);
    }

    [Fact]
    public async Task A_refused_skill_is_named_and_sync_does_not_succeed()
    {
        _push.Status = SkillPushStatus.Refused;

        var summary = await QuietSummary();

        Assert.Contains("Not backed up (1)", summary);
        Assert.Contains("Skill greet", summary);
        AssertNotLevel(summary);
        Assert.False((await Sync()).Succeeded);
    }

    [Fact]
    public async Task A_conflict_copy_an_earlier_pull_left_is_still_a_decision()
    {
        _memory.OpenConflicts.Add("notes.from-laptop.md");

        var summary = await QuietSummary();

        Assert.Contains("Needs a decision (1)", summary);
        Assert.Contains("notes.from-laptop.md", summary);
        AssertNotLevel(summary);
        Assert.False((await Sync()).Succeeded);
    }

    [Fact]
    public async Task A_conflict_both_the_push_and_the_pull_saw_counts_once()
    {
        _memory.Kept = true;
        _memory.OpenConflicts.Add("notes.from-laptop.md");

        Assert.Contains("Needs a decision (1)", await QuietSummary());
    }

    [Fact]
    public async Task Projects_without_a_checkout_are_named_once_with_a_count_past_three()
    {
        foreach (var name in new[] { "alpha", "beta", "gamma", "delta", "omega" })
            _memory.NotHere.Add(new MemoryPullAbsent(Guid.NewGuid(), name, 1));

        var summary = await QuietSummary();
        var syncStep = StepText(SetupStep.Memory, summaryFollows: true);
        var setupStep = StepText(SetupStep.Memory, summaryFollows: false);

        foreach (var text in new[] { summary, setupStep })
        {
            Assert.Contains("alpha, beta, gamma and 2 more.", text);
            Assert.Contains("`protostar memories list` names them all", text);
        }
        Assert.DoesNotContain("alpha", syncStep);
    }

    [Fact]
    public async Task A_step_in_which_nothing_moved_says_so_in_one_line()
    {
        await QuietSummary();

        Assert.Equal("Skills: already done. Nothing to push or pull.", StepText(SetupStep.Skills, summaryFollows: false));
        Assert.Equal("Agents: already done. Nothing to push or pull.", StepText(SetupStep.Agents, summaryFollows: false));
        Assert.Equal("Memory: already done. Nothing to push or pull.", StepText(SetupStep.Memory, summaryFollows: false));
    }

    [Fact]
    public async Task A_skill_changed_on_both_sides_keeps_each_command_on_its_own_line_once()
    {
        _signIn.Verification = SessionVerification.Verified;
        _skills.Status = SkillPullStatus.ChangedBoth;

        var sync = await Sync();
        var summary = Spectre.Console.Markup.Remove(string.Join('\n', SyncPresenter.Summary(sync)));
        var setupStep = StepText(SetupStep.Skills, summaryFollows: false);

        foreach (var text in new[] { summary, setupStep })
        {
            var lines = text.Split('\n');
            Assert.Single(lines, l => l.Contains("keep yours:") && l.Contains("protostar skills push ") && l.Contains(" --force"));
            Assert.Single(lines, l => l.Contains("keep theirs:") && l.Contains("protostar skills pull ") && l.Contains(" --force"));
            Assert.Single(lines, l => l.Contains("keep both:") && l.Contains(" --as NEW-NAME"));
        }
        Assert.Equal("Skills: needs a decision (1)", StepText(SetupStep.Skills, summaryFollows: true).Split('.')[0]);
        Assert.DoesNotContain("--force", StepText(SetupStep.Skills, summaryFollows: true));
    }

    [Fact]
    public async Task A_refused_skill_is_named_in_the_setup_step_and_only_counted_before_a_summary()
    {
        _push.Status = SkillPushStatus.Refused;
        await QuietSummary();

        Assert.Contains("\n  greet: refused:", StepText(SetupStep.Skills, summaryFollows: false));
        Assert.Equal("Skills: already done. Pushed: 1 not backed up.", StepText(SetupStep.Skills, summaryFollows: true));
    }

    // A step of the last run as it is printed, without its styles.
    private string StepText(SetupStep step, bool summaryFollows) => Spectre.Console.Markup.Remove(string.Join('\n',
        SetupPresenter.StepLines(_reported.Single(s => s.Step == step), new HarnessCatalog([]), $"protostar sessions push", summaryFollows)));

    // The summary of a sync in which nothing moved, apart from what the test set up.
    private async Task<string> QuietSummary()
    {
        _signIn.Verification = SessionVerification.Verified;
        _skills.Status = SkillPullStatus.UpToDate;
        _agentPull.Status = AgentPullStatus.UpToDate;
        _memory.Written = 0;
        return Spectre.Console.Markup.Remove(string.Join('\n', SyncPresenter.Summary(await Sync())));
    }

    private static void AssertNotLevel(string summary)
    {
        Assert.DoesNotContain("level with the registry", summary);
        Assert.DoesNotContain("Nothing to do", summary);
    }

    private async Task<SyncResult> Sync(string? projectStart = null)
    {
        _calls.Clear();
        _reported.Clear();
        var service = new SyncService(_signIn, Steps(), new HarnessCatalog(_harnesses), _clusters);
        return await service.RunAsync(new SyncScope(Registry, "/harness", projectStart), _reported.Add, CancellationToken.None);
    }

    private async Task<SetupResult> Run(bool yes, bool canAsk = false, string? projectStart = null)
    {
        _calls.Clear();
        _reported.Clear();
        var service = new SetupService(_signIn, _hooks, Steps(), _sessions, _defaultRegistry, _mcp, _clusters);
        var request = new SetupRequest(Registry, "/harness", new SignInOptions("dev", true, TimeSpan.FromMinutes(5)), yes, canAsk, projectStart);
        return await service.RunAsync(request, Interaction(), CancellationToken.None);
    }

    private SyncSteps Steps() => new(_push, _skills, _agentPush, _agentPull, _memory);

    private SetupInteraction Interaction() => new(
        _reported.Add,
        _ =>
        {
            _asked++;
            return _answer;
        },
        (_, sync) => sync(null));

    // ── fakes ─────────────────────────────────────────────────────────────────────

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

    private static readonly IHarness Harness = new FakeHarness();

    // What sync finds on this machine.
    private IHarness[] _harnesses = [Harness];

    private sealed class FakeSignIn : ISignInService
    {
        public List<string> Calls { get; set; } = [];
        public SessionVerification Verification { get; set; } = SessionVerification.NoSession;
        public SignInFailure Failure { get; set; } = SignInFailure.None;

        /// <summary>The access token in use, and why it cannot be used; <c>null</c> for a stored session.</summary>
        public AccessTokenInfo? Token { get; set; }
        public string? Problem { get; set; }
        public SignInOptions? Options { get; private set; }

        public Task<SessionCheck> CheckAsync(Uri registry, CancellationToken cancellationToken)
        {
            Calls.Add("check");
            return Task.FromResult(new SessionCheck(registry, null, Verification, "dev") { FromEnvironment = Token is not null || Problem is not null, Token = Token, Problem = Problem });
        }

        public Task<SignInResult> SignInWithTokenAsync(Uri registry, string value, CancellationToken cancellationToken) => throw new NotSupportedException();


        public Task<SignInResult> SignInAsync(Uri registry, SignInOptions options, CancellationToken cancellationToken)
        {
            Calls.Add("sign-in");
            Options = options;
            return Task.FromResult(new SignInResult(Failure, null, registry, "dev"));
        }
    }

    private sealed class FakeDefaultRegistry : IDefaultRegistryStore
    {
        public List<Uri> Saved { get; } = [];
        public bool Fails { get; set; }

        public bool Save(Uri registry)
        {
            Saved.Add(registry);
            return !Fails;
        }
    }

    private sealed class FakeHooks : IHookInstallService
    {
        public List<string> Calls { get; set; } = [];
        public HookChange Change { get; set; } = HookChange.Added;
        public bool NoHarness { get; set; }

        public HookRunResult Install(HookInstallOptions opts, HarnessSelector? select = null)
        {
            Calls.Add("hooks");
            return NoHarness
                ? HookRunResult.Nothing
                : new HookRunResult(HookRunFailure.None, null, [new HookApplyResult(Harness, new HookChangeSet(Change, "/harness/settings.json", "hooks"), null)]);
        }

        public HookRunResult Uninstall(HookInstallOptions opts, HarnessSelector? select = null) => throw new NotSupportedException();
    }

    private sealed class FakePush : ISkillPushService
    {
        public List<string> Calls { get; set; } = [];
        public List<SkillPushRequest> Requests { get; } = [];
        public SkillPushStatus Status { get; set; } = SkillPushStatus.Unchanged;
        public SkillPushRunFailure Failure { get; set; } = SkillPushRunFailure.None;

        public Task<SkillPushRunResult> PushAsync(SkillPushRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("push");
            Requests.Add(request);
            var registry = new Uri(Registry);
            var skill = new DiscoveredSkill { Name = "greet", Scope = SkillScope.Global, Path = "/harness/skills/greet" };
            return Task.FromResult(Failure != SkillPushRunFailure.None
                ? SkillPushRunResult.Fail(Failure, null, registry)
                : new SkillPushRunResult(SkillPushRunFailure.None, null, registry, [new SkillPushEntry(skill, new SkillPushOutcome(Status, 1, null))]));
        }
    }

    private sealed class FakeAgentPush : IAgentPushService
    {
        public List<string> Calls { get; set; } = [];
        public List<AgentPushRequest> Requests { get; } = [];

        public Task<AgentPushRunResult> PushAsync(AgentPushRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("agents push");
            Requests.Add(request);
            var agent = new DiscoveredAgent { Name = "reviewer", Scope = AgentScope.Personal, Path = "/harness/agents/reviewer.md", RelativePath = "reviewer.md" };
            return Task.FromResult(new AgentPushRunResult(AgentPushRunFailure.None, null, new Uri(Registry), [new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Unchanged, 1, null))]));
        }

        public IReadOnlyList<DiscoveredAgent> Changed(string? harnessHome, string? projectStart, string? registry) => throw new NotSupportedException();
    }

    private sealed class FakeAgentPull : IAgentPullService
    {
        public List<string> Calls { get; set; } = [];
        public List<AgentPullRequest> Requests { get; } = [];
        public AgentPullStatus Status { get; set; } = AgentPullStatus.Installed;
        public AgentPullRunFailure Failure { get; set; } = AgentPullRunFailure.None;

        public Task<AgentRemoteResult> CompareAsync(AgentRemoteRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AgentPullRunResult> DismissAsync(AgentPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AgentPullRunResult> PullAsync(AgentPullRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("agents pull");
            Requests.Add(request);
            var registry = new Uri(Registry);
            return Task.FromResult(Failure != AgentPullRunFailure.None
                ? AgentPullRunResult.Fail(Failure, "This registry is too old for reading agents. Update the registry.", registry)
                : new AgentPullRunResult(AgentPullRunFailure.None, null, registry, [new AgentPullEntry(Harness, "reviewer", Status, 1, "/harness/agents/reviewer.md", null)]));
        }
    }

    private sealed class FakeSkills : ISkillPullService
    {
        public List<string> Calls { get; set; } = [];
        public SkillPullStatus Status { get; set; } = SkillPullStatus.Installed;

        /// <summary>The statuses of more skills in the same pull, after "greet".</summary>
        public List<SkillPullStatus> Others { get; } = [];
        public SkillPullRunFailure Failure { get; set; } = SkillPullRunFailure.None;

        public Task<SkillRemoteResult> CompareAsync(SkillRemoteRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SkillPullRunResult> DismissAsync(SkillPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>Marks the "greet" entry as dismissed (`skills dismiss`).</summary>
        public bool Dismissed { get; set; }

        public Task<SkillPullRunResult> PullAsync(SkillPullRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("pull");
            Assert.Empty(request.Names);
            Assert.False(request.Force);
            var registry = new Uri(Registry);
            return Task.FromResult(Failure != SkillPullRunFailure.None
                ? SkillPullRunResult.Fail(Failure, null, registry)
                : new SkillPullRunResult(SkillPullRunFailure.None, null, registry,
                [
                    new SkillPullEntry(Harness, "greet", Status, 1, "/harness/skills/greet", null, Dismissed: Dismissed),
                    .. Others.Select((status, i) => new SkillPullEntry(Harness, $"other{i}", status, 1, $"/harness/skills/other{i}", null)),
                ]));
        }
    }

    private sealed class FakeSessions : ISessionSyncService
    {
        private List<TranscriptStatus> _transcripts = [];

        public List<string> Calls { get; set; } = [];
        public TranscriptSyncStatus SyncStatus { get; set; } = TranscriptSyncStatus.Uploaded;

        public void Pending(params (string Key, TranscriptKind Kind, string? Parent, long Bytes)[] transcripts) =>
            _transcripts = [.. transcripts.Select(t => new TranscriptStatus(
                new LocalTranscript("fake", t.Key, t.Kind, t.Parent, $"/harness/{t.Key}.jsonl", null),
                t.Bytes, 0, t.Bytes, false, null, DateTimeOffset.UnixEpoch))];

        public SessionStatusResult Status(string? registry, string? harnessId, string? harnessHome)
        {
            Calls.Add("status");
            return new SessionStatusResult(SessionSyncFailure.None, null, new Uri(Registry), _transcripts);
        }

        public Task<SessionSyncResult> SyncAsync(SessionSyncRequest request, IProgress<SessionSyncProgress>? progress, CancellationToken cancellationToken)
        {
            Calls.Add("sync");
            var outcomes = _transcripts.Select(t => new TranscriptSyncOutcome(t.Transcript, SyncStatus, t.BytesPending, 0, false, null)).ToList();
            return Task.FromResult(new SessionSyncResult(SessionSyncFailure.None, null, new Uri(Registry), outcomes));
        }

        public Task<SessionStatusResult> VerifyAsync(string? registry, string? harnessId, string? harnessHome, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SessionListResult> ListAsync(string? registry, string? harnessHome, TranscriptListQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeMemory : IMemorySyncService
    {
        public Task<MemoryChangeStart> StartChangeAsync(MemoryChangeRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MemoryChangeResult> FinishChangeAsync(MemoryDraft draft, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MemoryDeleteStart> FindDeleteAsync(MemoryDeleteRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MemoryDeleteResult> DeleteAsync(MemoryDeleteTarget target, CancellationToken cancellationToken) => throw new NotSupportedException();

        public List<string> Calls { get; set; } = [];
        public List<MemoryPullRequest> Requests { get; } = [];
        public int Written { get; set; } = 1;
        public int Uploaded { get; set; }
        public SessionSyncFailure PushFailure { get; set; }
        public List<SkippedMemoryFolder> Skipped { get; } = [];
        public List<MemoryPullAbsent> NotHere { get; } = [];
        public List<string> OpenConflicts { get; } = [];
        public List<MemoryPushRequest> PushRequests { get; } = [];
        public bool Kept { get; set; }
        public bool NoHarness { get; set; }
        public string? Error { get; set; }

        public Task<MemoryPushResult> PushAsync(MemoryPushRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("memories push");
            PushRequests.Add(request);
            var folder = new MemoryFolderOutcome("-src-repo", "/src/repo", "repo", Uploaded, 0, 1, [], null) { MemoryFolder = "/harness/projects/-src-repo/memory", Conflicts = OpenConflicts };
            return Task.FromResult(PushFailure != SessionSyncFailure.None
                ? MemoryPushResult.Fail(PushFailure, null, new Uri(Registry))
                : new MemoryPushResult(SessionSyncFailure.None, null, new Uri(Registry), "this-machine", NoHarness ? [] : [folder], Skipped));
        }

        public MemoryStatusResult Status(string? registry, string? harnessHome) => throw new NotSupportedException();

        public Task<MemoryListResult> ListAsync(MemoryListRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MemoryPullResult> PullAsync(MemoryPullRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("memories pull");
            Requests.Add(request);
            var notes = Kept ? new[] { new MemoryPullNote("notes.md", MemoryPullNoteKind.Conflicted, ["laptop"], "notes.from-laptop.md") } : [];
            var folder = new MemoryPullFolder("repo", "/src/repo", "/harness/projects/-src-repo/memory", Written, 0, 1, notes, Error);
            return Task.FromResult(new MemoryPullResult(SessionSyncFailure.None, null, new Uri(Registry), 1, NoHarness ? [] : [folder], NotHere) { NoHarness = NoHarness });
        }
    }

    private sealed class FakeMcp : IMcpRegistrar
    {
        public List<string> Calls { get; set; } = [];
        public McpRegistrationOutcome Outcome { get; set; } = McpRegistrationOutcome.Registered;
        public string? HarnessHome { get; private set; }

        public McpRegistrationResult Register(string? harnessHome)
        {
            Calls.Add("mcp");
            HarnessHome = harnessHome;
            return new McpRegistrationResult(Outcome, "claude mcp add --scope user protostar -- /bin/protostar mcp");
        }
    }
}
