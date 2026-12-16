using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Mcp;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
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
    private readonly FakeCheckouts _checkouts = new();
    private readonly FakeConfiguration _configuration = new();
    private readonly FakeConfigurations _configurations = new();
    private readonly FakeMachine _machine = new();
    private Protostar.Cli.Sync.PullAnswer _configurationAnswer = Protostar.Cli.Sync.PullAnswer.NoTerminal;
    private readonly FakeNewItems _newItems = new();
    private PlanAnswer _planAnswer = PlanAnswer.Yes;
    private readonly List<(SetupPlan Plan, bool Ask)> _plans = [];
    private readonly FakePlanner _planner = new();
    private readonly List<string> _calls = [];
    private readonly List<SetupStepResult> _reported = [];
    private bool _answer;
    private int _asked;

    public SetupServiceTests()
    {
        _planner.Calls = _signIn.Calls = _hooks.Calls = _push.Calls = _skills.Calls = _memory.Calls = _sessions.Calls = _agentPush.Calls = _agentPull.Calls = _mcp.Calls = _calls;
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
            [SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Done, SetupOutcome.Done],
            result.Steps.Select(s => s.Outcome));
        Assert.Equal(result.Steps, _reported);
        Assert.True(result.Succeeded);
        Assert.False(result.NothingChanged);
        Assert.Equal(0, _asked);
    }

    [Fact]
    public async Task Machine_name_names_this_machine_once_signed_in()
    {
        await Run(yes: true, machineName: "work-laptop");

        Assert.Equal(["work-laptop"], _machine.Renames);
    }

    [Fact]
    public async Task Machine_name_names_nothing_when_the_sign_in_failed()
    {
        _signIn.Failure = SignInFailure.Rejected;

        await Run(yes: true, machineName: "work-laptop");

        Assert.Empty(_machine.Renames);
    }

    [Fact]
    public async Task Without_machine_name_the_machine_keeps_its_name()
    {
        await Run(yes: true);

        Assert.Empty(_machine.Renames);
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

        _configuration.Created = false;

        var result = await Run(yes: true);

        Assert.All(result.Steps, s => Assert.Equal(SetupOutcome.AlreadyDone, s.Outcome));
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

        _hooks.Change = HookChange.Unchanged;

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

        _hooks.Change = HookChange.Unchanged;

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
        var service = new SetupService(_signIn, _hooks, Steps(), _sessions, _defaultRegistry, _mcp, _clusters, _checkouts, _configuration, _machine, _newItems);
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

    [Fact]
    public async Task Setup_applies_its_clusters_configuration_after_memory_and_unanswered_leaves_it_as_a_decision()
    {
        _clusters.Report = new ClusterReport("containers");
        _clusters.Configuration = new Protostar.Cli.Registry.RemoteClusterMember(Guid.NewGuid(), "global");
        _configurations.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));

        var result = await Run(yes: false, canAsk: true);

        var step = result.Steps.Single(s => s.Step == SetupStep.ClusterConfiguration);
        Assert.Equal(SetupOutcome.NeedsDecision, step.Outcome);
        Assert.Empty(_configurations.Applied);
        Assert.Equal([SetupStep.ClusterConfiguration, SetupStep.Configuration], result.Steps.Select(s => s.Step).Where(s => s is SetupStep.ClusterConfiguration or SetupStep.Configuration));
        Assert.Contains("1 configuration choice needs a decision", string.Join('\n', SetupPresenter.Closing(result).Lines));
        Assert.Contains("protostar configs pull global --yes", StepText(SetupStep.ClusterConfiguration, summaryFollows: false));
    }

    [Fact]
    public async Task Setup_without_a_clusters_configuration_applies_none()
    {
        _configurations.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));

        var result = await Run(yes: true);

        Assert.Empty(_configurations.Planned);
        Assert.DoesNotContain(result.Steps, s => s.Step == SetupStep.ClusterConfiguration);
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
        Assert.Equal(["skills", "agents", "memory", "configuration"], json["steps"]!.AsArray().Select(s => s!["step"]!.GetValue<string>()));
        Assert.All(json["steps"]!.AsArray(), s => Assert.Null(s!["pushed"]));
        // A read-only access token backs nothing up, the setup included, and is not left out: pullOnly says it.
        Assert.Equal("readOnlyToken", json["steps"]![3]!["skip"]!.GetValue<string>());
        Assert.Null(json["steps"]![3]!["snapshot"]);
        Assert.Equal(0, _configurations.BackedUp);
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
        Assert.Contains("nothing was backed up from here (the access token is read-only)", lines[^1]);
        Assert.Contains("read-only, so nothing is backed up from here. 1 session", StepText(SetupStep.Sessions, summaryFollows: false));
    }

    [Fact]
    public async Task A_setup_that_changed_something_closes_with_the_milestone_and_one_next_step()
    {
        _signIn.Verification = SessionVerification.Verified;

        var result = await Run(yes: true);
        var lines = SetupPresenter.Closing(result).Lines.Select(Spectre.Console.Markup.Remove).ToList();

        Assert.False(result.NothingChanged);
        Assert.Equal("This machine is set up.", lines[0]);
        Assert.Equal("  The hooks back up your work from here. `protostar sync` brings in what your other machines add.", lines[1]);
        Assert.StartsWith("  On this machine now:", lines[^1]);
        Assert.DoesNotContain(lines, l => l.Contains("again changes nothing"));
    }

    [Fact]
    public async Task With_a_read_only_token_the_next_step_does_not_promise_the_hooks_back_anything_up()
    {
        _signIn.Verification = SessionVerification.Verified;
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };

        var lines = SetupPresenter.Closing(await Run(yes: true)).Lines.Select(Spectre.Console.Markup.Remove).ToList();

        Assert.Equal("  `protostar sync` brings in what your other machines add.", lines[1]);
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
        Assert.Equal([SetupStep.Skills, SetupStep.Agents, SetupStep.Memory, SetupStep.Configuration], result.Steps.Select(s => s.Step));
        Assert.Equal(1, _configurations.BackedUp);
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
    public async Task A_sync_that_brought_skills_down_closes_with_the_milestone_and_one_next_step()
    {
        _signIn.Verification = SessionVerification.Verified;
        _push.Status = SkillPushStatus.Unchanged;
        _skills.Status = SkillPullStatus.Installed;
        _agentPull.Status = AgentPullStatus.UpToDate;
        _memory.Written = 0;

        var lines = SyncPresenter.Summary(await Sync()).Select(Spectre.Console.Markup.Remove).ToList();

        Assert.Equal(2, lines.Count);
        Assert.Matches(@"^This machine is level with the registry: 1 skill came down\.$", lines[0]);
        Assert.Equal("  New Claude Code sessions here pick it up.", lines[1]);
    }

    [Fact]
    public async Task A_sync_that_backed_something_up_says_where_it_goes_next()
    {
        _signIn.Verification = SessionVerification.Verified;
        _push.Status = SkillPushStatus.Created;
        _skills.Status = SkillPullStatus.UpToDate;
        _agentPull.Status = AgentPullStatus.UpToDate;
        _memory.Written = 0;

        var lines = SyncPresenter.Summary(await Sync()).Select(Spectre.Console.Markup.Remove).ToList();

        Assert.Contains("went up", lines[0]);
        Assert.Equal("  Your other machines get it with `protostar sync`.", lines[^1]);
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
    public async Task Another_projects_skill_already_in_its_checkout_here_is_not_left_out_and_level_is_claimed()
    {
        _skills.Others.Add(SkillPullStatus.OtherProject);
        _skills.InACheckout = true;

        var summary = await QuietSummary();

        Assert.DoesNotContain("other projects", summary);
        Assert.DoesNotContain("left out", summary);
        Assert.Contains("level with the registry", summary);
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

    // ── #256: an access token, checkouts already cloned, and the configuration step ──────────────

    [Fact]
    public async Task An_access_token_signs_in_without_a_browser()
    {
        var result = await Run(yes: true, token: "protostar_pat_abc");

        Assert.Equal("protostar_pat_abc", _signIn.GivenToken);
        Assert.DoesNotContain("sign-in", _calls);
        Assert.Equal(SetupOutcome.Done, result.Steps[0].Outcome);
        Assert.Contains("with the access token 'laptop'", StepText(SetupStep.SignIn, summaryFollows: false));
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task A_read_only_access_token_pulls_only_and_the_last_line_says_nothing_was_backed_up()
    {
        _signIn.GivenReadOnly = true;

        var result = await Run(yes: true, token: "protostar_pat_abc");

        Assert.DoesNotContain(_calls, c => c.Contains("push"));
        Assert.DoesNotContain("configs push", _configuration.Calls);
        Assert.Contains("Not backed up: the access token is read-only.", StepText(SetupStep.Configuration, summaryFollows: false));
        var (_, lines) = SetupPresenter.Closing(result);
        Assert.Contains("nothing was backed up from here (the access token is read-only)", Spectre.Console.Markup.Remove(lines[^1]));
    }

    [Fact]
    public async Task An_access_token_is_not_stored_while_PROTOSTAR_TOKEN_is_set()
    {
        _signIn.Verification = SessionVerification.Verified;
        _signIn.Token = new AccessTokenInfo { Name = "ci" };

        var result = await Run(yes: true, token: "protostar_pat_abc");

        Assert.Null(_signIn.GivenToken);
        Assert.Equal(SetupOutcome.Failed, result.Steps[0].Outcome);
        Assert.Contains("PROTOSTAR_TOKEN is set", StepText(SetupStep.SignIn, summaryFollows: false));
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Checkouts_are_looked_for_in_the_folder_setup_runs_in_and_each_named_folder()
    {
        await Run(yes: true, projectStart: "/home/me", projects: ["/srv/repos"]);

        Assert.Equal(["/home/me", "/srv/repos"], Assert.Single(_checkouts.Roots));
    }

    [Fact]
    public async Task A_found_checkout_gets_its_projects_skills_agents_and_memory()
    {
        _skills.ProjectSkills["acme-web"] = "deploy";
        _checkouts.Found.Add(new FoundCheckout("/repos/acme-web", Guid.NewGuid(), "acme-web"));

        var result = await Run(yes: true, projectStart: "/home/me");

        Assert.Equal([SetupStep.SignIn, SetupStep.Hooks, SetupStep.Checkouts, SetupStep.Skills], result.Steps.Take(4).Select(s => s.Step));
        Assert.Equal(["/home/me", "/repos/acme-web"], _skills.Requests.Select(r => r.ProjectStart));
        Assert.Equal(["/home/me", "/repos/acme-web"], _agentPull.Requests.Select(r => r.ProjectStart));
        Assert.Equal(["/repos/acme-web"], Assert.Single(_memory.Requests).Scan);

        // The skill is listed once, as installed in the checkout, not also as another project's.
        var skills = result.Steps.Single(s => s.Step == SetupStep.Skills).Skills!.Entries;
        var deploy = Assert.Single(skills, e => e.Name == "deploy");
        Assert.Equal(SkillPullStatus.Installed, deploy.Status);
        Assert.Single(skills, e => e.Name == "greet");

        Assert.Contains("Checkouts: found 1 checkout of your projects in /home/me", StepText(SetupStep.Checkouts, summaryFollows: false));
        Assert.Contains("acme-web (/repos/acme-web)", StepText(SetupStep.Checkouts, summaryFollows: false));
        var (_, lines) = SetupPresenter.Closing(result);
        Assert.Contains(lines, l => l.Contains("untracked files"));
    }

    [Fact]
    public async Task No_checkouts_found_is_not_reported_unless_a_folder_was_named()
    {
        var quiet = await Run(yes: true, projectStart: "/home/me");
        Assert.DoesNotContain(quiet.Steps, s => s.Step == SetupStep.Checkouts);

        var named = await Run(yes: true, projectStart: "/home/me", projects: ["/srv/repos"]);
        var step = named.Steps.Single(s => s.Step == SetupStep.Checkouts);
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.NoCheckouts), (step.Outcome, step.Skip));
        Assert.True(named.Succeeded);
        Assert.True(SetupPresenter.Closing(named).Clean);
        Assert.Contains("--projects DIR", StepText(SetupStep.Checkouts, summaryFollows: false));
    }

    [Fact]
    public async Task The_configuration_step_backs_up_this_machine_and_names_the_others_without_applying_one()
    {
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "vm-dev-01", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));

        var result = await Run(yes: true);

        var step = result.Steps.Single(s => s.Step == SetupStep.Configuration);
        Assert.Equal(SetupOutcome.Done, step.Outcome);
        Assert.Equal(["configs others", "configs push"], _configuration.Calls);
        var text = StepText(SetupStep.Configuration, summaryFollows: false);
        Assert.Contains("Backed up this machine's Claude Code setup as version 3: its settings changed since version 2.", text);
        Assert.Contains("In the registry: the setup of vm-dev-01.", text);
        Assert.Contains("protostar configs pull --machine vm-dev-01", text);
        Assert.Contains("1 other machine's setup in the registry, not applied here", Spectre.Console.Markup.Remove(SetupPresenter.NowAndLeft(result)));
    }

    [Fact]
    public async Task The_configuration_the_cluster_carries_is_applied_and_not_left_to_choose()
    {
        _clusters.Report = new ClusterReport("containers");
        _clusters.Configuration = new Protostar.Cli.Registry.RemoteClusterMember(Guid.NewGuid(), "global");
        _configurations.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));
        _configuration.Named!.Add(new RemoteConfiguration(Guid.NewGuid(), "global", "claude-code", 2, 1, "h", 9, 80, DateTimeOffset.UtcNow));
        _configuration.Named!.Add(new RemoteConfiguration(Guid.NewGuid(), "work", "claude-code", 1, 1, "h", 9, 80, DateTimeOffset.UtcNow));
        _configurationAnswer = Protostar.Cli.Sync.PullAnswer.Write;

        var result = await Run(yes: true);

        Assert.Equal(SetupOutcome.Done, result.Steps.Single(s => s.Step == SetupStep.ClusterConfiguration).Outcome);
        var text = Spectre.Console.Markup.Remove(StepText(SetupStep.Configuration, summaryFollows: false));
        Assert.Contains("In the registry: the configuration work.", text);
        Assert.Contains("Setup applies only the configuration your cluster carries (global)", text);
        var closing = Spectre.Console.Markup.Remove(SetupPresenter.NowAndLeft(result));
        Assert.Contains("the configuration global from the registry.", closing);
        Assert.Contains("1 configuration in the registry, not applied here", closing);
    }

    [Fact]
    public async Task A_named_configuration_is_named_first_and_is_the_example_to_pull()
    {
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "vm-dev-01", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));
        _configuration.Named!.Add(new RemoteConfiguration(Guid.NewGuid(), "global", "claude-code", 2, 1, "h", 9, 80, DateTimeOffset.UtcNow));

        var result = await Run(yes: true);

        var text = StepText(SetupStep.Configuration, summaryFollows: false);
        Assert.Contains("In the registry: the configuration global; the setup of vm-dev-01.", text);
        Assert.Contains("protostar configs pull global", text);
        Assert.DoesNotContain("--machine", text);
        Assert.Contains("1 configuration, 1 other machine's setup in the registry", Spectre.Console.Markup.Remove(SetupPresenter.NowAndLeft(result)));
    }

    [Fact]
    public async Task A_registry_from_before_named_configurations_still_names_the_other_machines()
    {
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "vm-dev-01", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));
        _configuration.Named = null;

        await Run(yes: true);

        Assert.Contains("protostar configs pull --machine vm-dev-01", StepText(SetupStep.Configuration, summaryFollows: false));
    }

    // cli#307, cli#346: setup offers the old machine's settings on a terminal, as a line of its plan that is off, and its one
    // question turns it on. Never without someone to ask.

    [Fact]
    public async Task On_a_terminal_the_plan_offers_the_one_other_machines_setup_and_its_answer_applies_it_before_the_backup()
    {
        var oldLaptop = new RemoteSnapshot(Guid.NewGuid(), "old-laptop", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow);
        _configuration.Others.Add(oldLaptop);
        _configuration.Plans.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));
        _planAnswer = PlanAnswer.Also;

        var result = await Run(yes: false, canAsk: true);

        Assert.Equal(["configs others", $"configs plan {oldLaptop.MachineId}", "configs apply", "configs push"], _configuration.Calls);
        var (plan, ask) = Assert.Single(_plans);
        Assert.True(ask);
        Assert.True(plan.Offers);
        Assert.Equal("old-laptop", plan.Offer!.Machine);
        var step = result.Steps.Single(s => s.Step == SetupStep.Configuration);
        Assert.Equal(SetupOutcome.Done, step.Outcome);
        var text = Spectre.Console.Markup.Remove(StepText(SetupStep.Configuration, summaryFollows: false));
        Assert.Contains("Applied old-laptop's settings here, version 3: 1 added.", text);
        Assert.DoesNotContain("other machine's setup", Spectre.Console.Markup.Remove(SetupPresenter.NowAndLeft(result)));
    }

    [Fact]
    public async Task A_plain_yes_to_the_plan_leaves_the_offered_settings_off_and_keeps_the_hint()
    {
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "old-laptop", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));
        _configuration.Plans.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));
        _planAnswer = PlanAnswer.Yes;

        var result = await Run(yes: false, canAsk: true);

        Assert.Empty(_configuration.Plans.Applied);
        Assert.True(Assert.Single(_plans).Plan.Offers);
        Assert.Contains("hooks", _calls);
        var text = Spectre.Console.Markup.Remove(StepText(SetupStep.Configuration, summaryFollows: false));
        Assert.Contains("Not applied, as you chose.", text);
        Assert.Contains("protostar configs pull --machine old-laptop", text);
        Assert.Contains("1 other machine's setup in the registry, not applied here", Spectre.Console.Markup.Remove(SetupPresenter.NowAndLeft(result)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task With_yes_setup_never_applies_another_machines_setup(bool yes, bool canAsk)
    {
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "old-laptop", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));
        _configuration.Plans.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));
        _planAnswer = PlanAnswer.Also;

        await Run(yes, canAsk);

        Assert.Equal(["configs others", "configs push"], _configuration.Calls);
        Assert.Null(Assert.Single(_plans).Plan.Offer);
        var text = Spectre.Console.Markup.Remove(StepText(SetupStep.Configuration, summaryFollows: false));
        Assert.Contains("only when you name it with --settings-from", text);
        Assert.Contains("protostar configs pull --machine old-laptop", text);
        Assert.Contains("protostar setup --settings-from old-laptop", text);
    }

    [Fact]
    public void Only_the_one_other_setup_or_the_clearly_newest_is_offered()
    {
        RemoteSnapshot At(string name, int daysAgo) => new(Guid.NewGuid(), name, "linux", "claude-code", 1, "h", 1, 1, DateTimeOffset.UtcNow.AddDays(-daysAgo));
        var old = At("old-laptop", 1);

        Assert.Null(SetupOffer.Candidate([]));
        Assert.Same(old, SetupOffer.Candidate([old]));
        Assert.Same(old, SetupOffer.Candidate([old, At("retired", 60)]));
        Assert.Null(SetupOffer.Candidate([old, At("desktop", 3)]));
    }

    [Fact]
    public async Task With_a_read_only_access_token_the_configuration_step_is_skipped_not_already_done()
    {
        _signIn.Verification = SessionVerification.Verified;
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };

        var result = await Run(yes: true);

        Assert.Equal((SetupOutcome.Skipped, SetupSkip.ReadOnlyToken), Outcome(result, SetupStep.Configuration));
        Assert.DoesNotContain("configs push", _configuration.Calls);
        Assert.StartsWith("Configuration: skipped. Not backed up: the access token is read-only.", StepText(SetupStep.Configuration, summaryFollows: false));
    }

    [Fact]
    public async Task A_machine_with_no_sessions_has_nothing_to_do_rather_than_already_done()
    {
        var result = await Run(yes: true);

        Assert.StartsWith("Sessions: nothing to do. No session transcripts on this machine yet.", StepText(SetupStep.Sessions, summaryFollows: false));
    }

    [Fact]
    public async Task Setup_that_could_not_reach_the_registry_does_not_say_nothing_from_it_is_here()
    {
        _signIn.Verification = SessionVerification.Unreachable;

        var result = await Run(yes: true);

        var last = Spectre.Console.Markup.Remove(SetupPresenter.NowAndLeft(result));
        Assert.DoesNotContain("Nothing from the registry is on this machine", last);
        Assert.StartsWith("What this machine has from the registry was not checked.", last);
    }

    [Fact]
    public async Task Each_backup_setup_ran_is_recorded_for_status_as_a_commands()
    {
        _push.Status = SkillPushStatus.Created;
        _memory.Uploaded = 1;
        _sessions.Pending(("s1", TranscriptKind.Session, null, 100));
        var records = new List<Protostar.Cli.Capture.CaptureRecord>();

        var result = await Run(yes: true);
        foreach (var step in result.Steps)
            SetupPresenter.RecordSettled(step, records.Add);

        Assert.Equal(
            [Protostar.Cli.Capture.CaptureKind.Skills, Protostar.Cli.Capture.CaptureKind.Agents, Protostar.Cli.Capture.CaptureKind.Memory, Protostar.Cli.Capture.CaptureKind.Configuration, Protostar.Cli.Capture.CaptureKind.Sessions],
            records.Select(r => r.Kind));
        Assert.All(records, r => Assert.True(r is { Ok: true, FromCommand: true }));
    }

    [Fact]
    public async Task Setup_json_has_one_record_per_step_with_its_outcome_and_message()
    {
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "old-laptop", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));
        _mcp.Outcome = McpRegistrationOutcome.NoClaudeCommand;

        var result = await Run(yes: true);
        var json = SetupJson.Object(result, new HarnessCatalog([]), $"protostar sessions push");

        Assert.True(json["ok"]!.GetValue<bool>());
        var steps = json["steps"]!.AsArray();
        Assert.Equal(["signIn", "hooks", "skills", "agents", "memory", "configuration", "mcp", "sessions"], steps.Select(s => s!["step"]!.GetValue<string>()));
        Assert.All(steps, s => Assert.False(string.IsNullOrEmpty(s!["message"]?.GetValue<string>())));
        Assert.All(steps, s => Assert.DoesNotContain("[/]", s!["message"]!.GetValue<string>()));
        var configuration = steps.Single(s => s!["step"]!.GetValue<string>() == "configuration")!;
        Assert.Equal(3, configuration["backedUp"]!["version"]!.GetValue<int>());
        Assert.Equal(["old-laptop"], configuration["otherMachines"]!.AsArray().Select(m => m!.GetValue<string>()));
        Assert.Equal("skipped", steps.Single(s => s!["step"]!.GetValue<string>() == "mcp")!["outcome"]!.GetValue<string>());
        Assert.Contains("claude mcp add", steps.Single(s => s!["step"]!.GetValue<string>() == "mcp")!["command"]!.GetValue<string>());
        Assert.Empty(json["new"]!.AsArray());
    }

    // cli#307: what another machine added since the last sync is asked about once on a terminal, and named otherwise.

    [Fact]
    public async Task Sync_on_a_terminal_asks_once_and_a_no_leaves_the_new_items_in_the_registry()
    {
        _signIn.Verification = SessionVerification.Verified;
        _newItems.Items.Add(new NewItem(ClusterItemKind.Skill, "sofia-sql-style", null, null, "council-5"));
        _newItems.Items.Add(new NewItem(ClusterItemKind.Agent, "sofia-sql-reviewer", null, null, "council-5"));
        var asked = new List<IReadOnlyList<NewItem>>();

        var result = await Sync(confirmNew: items =>
        {
            asked.Add(items);
            return false;
        });

        Assert.Equal(2, Assert.Single(asked).Count);
        Assert.Equal([("sofia-sql-style", (Guid?)null)], _skills.Requests.Single().Held);
        Assert.Equal([("sofia-sql-reviewer", (Guid?)null)], _agentPull.Requests.Single().Held);
        Assert.All(result.New, i => Assert.True(i.Declined));
        Assert.Equal(["sofia-sql-style", "sofia-sql-reviewer"], _newItems.Declined.Select(i => i.Name));
        var summary = Spectre.Console.Markup.Remove(string.Join('\n', SyncPresenter.Summary(result)));
        Assert.Contains("sofia-sql-style: not installed, as you chose (new, from council-5); not asked again until it changes. `protostar skills pull sofia-sql-style` installs it.", summary);
        Assert.Contains("sofia-sql-reviewer: not installed, as you chose (new, from council-5); not asked again until it changes. `protostar agents pull sofia-sql-reviewer` installs it.", summary);
        Assert.All(SyncJson.Object(result, new HarnessCatalog([]))["new"]!.AsArray(), i => Assert.True(i!["declined"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task Sync_piped_installs_the_new_items_and_names_each_with_its_machine()
    {
        _signIn.Verification = SessionVerification.Verified;
        _skills.Status = SkillPullStatus.UpToDate;
        _skills.Others.Add(SkillPullStatus.Installed);
        _newItems.Items.Add(new NewItem(ClusterItemKind.Skill, "other0", null, null, "council-5"));

        var result = await Sync();

        Assert.Empty(_skills.Requests.Single().Held);
        Assert.DoesNotContain(result.New, i => i.Declined);
        Assert.Empty(_newItems.Declined);
        Assert.Contains("other0: installed v1 (new, from council-5)", Spectre.Console.Markup.Remove(StepText(SetupStep.Skills, summaryFollows: true)));
        var item = Assert.Single(SyncJson.Object(result, new HarnessCatalog([]))["new"]!.AsArray())!;
        Assert.Equal(("skill", "other0", "council-5", false),
            (item["type"]!.GetValue<string>(), item["name"]!.GetValue<string>(), item["machine"]!.GetValue<string>(), item["declined"]!.GetValue<bool>()));
    }

    // cli#316: a no is remembered, so the next sync leaves the same version out without asking again.

    [Fact]
    public async Task Sync_does_not_ask_again_about_what_was_declined_before_and_still_leaves_it_out()
    {
        _signIn.Verification = SessionVerification.Verified;
        _newItems.Items.Add(new NewItem(ClusterItemKind.Skill, "py-style", null, null, "old-laptop", 1) { Declined = true, DeclinedBefore = true });
        _newItems.Items.Add(new NewItem(ClusterItemKind.Agent, "sql-reviewer", null, null, "old-laptop", 2));
        var asked = new List<IReadOnlyList<NewItem>>();

        var result = await Sync(confirmNew: items =>
        {
            asked.Add(items);
            return true;
        });

        Assert.Equal(["sql-reviewer"], Assert.Single(asked).Select(i => i.Name));
        Assert.Equal([("py-style", (Guid?)null)], _skills.Requests.Single().Held);
        Assert.Empty(_agentPull.Requests.Single().Held);
        Assert.Empty(_newItems.Declined);
        var summary = Spectre.Console.Markup.Remove(string.Join('\n', SyncPresenter.Summary(result)));
        Assert.Contains("Left out:", summary);
        Assert.Contains("py-style: not installed, as you chose before (from old-laptop); not asked again until it changes. `protostar skills pull py-style` installs it.", summary);
        var json = SyncJson.Object(result, new HarnessCatalog([]))["new"]!.AsArray();
        var skill = json.Single(i => i!["name"]!.GetValue<string>() == "py-style")!;
        Assert.Equal((true, true, 1), (skill["declined"]!.GetValue<bool>(), skill["declinedBefore"]!.GetValue<bool>(), skill["version"]!.GetValue<int>()));
        var agent = json.Single(i => i!["name"]!.GetValue<string>() == "sql-reviewer")!;
        Assert.Equal((false, false), (agent["declined"]!.GetValue<bool>(), agent["declinedBefore"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task Sync_with_only_items_declined_before_asks_nothing_even_on_a_terminal()
    {
        _signIn.Verification = SessionVerification.Verified;
        _newItems.Items.Add(new NewItem(ClusterItemKind.Skill, "py-style", null, null, "old-laptop", 1) { Declined = true, DeclinedBefore = true });

        var result = await Sync(confirmNew: _ => throw new InvalidOperationException("Asked about an item declined before."));

        Assert.Equal([("py-style", (Guid?)null)], _skills.Requests.Single().Held);
        Assert.Contains("as you chose before", Spectre.Console.Markup.Remove(string.Join('\n', SyncPresenter.Summary(result))));
    }

    [Fact]
    public async Task Setup_leaves_out_what_was_declined_before_and_does_not_put_it_in_its_plan()
    {
        _signIn.Verification = SessionVerification.Verified;
        _newItems.Items.Add(new NewItem(ClusterItemKind.Skill, "py-style", null, null, "old-laptop", 1) { Declined = true, DeclinedBefore = true });

        var result = await Run(yes: true, canAsk: false);

        Assert.Equal([("py-style", (Guid?)null)], _skills.Requests.Single().Held);
        Assert.Contains("1 new item from other machines, as you chose", Spectre.Console.Markup.Remove(SetupPresenter.NowAndLeft(result)));
    }

    [Fact]
    public async Task Setup_puts_new_items_in_its_plan_and_asks_about_them_with_it()
    {
        _signIn.Verification = SessionVerification.Verified;
        _newItems.Items.Add(new NewItem(ClusterItemKind.Skill, "sofia-sql-style", null, null, "council-5"));

        var result = await Run(yes: false, canAsk: true);

        Assert.Equal([true], _plans.Select(p => p.Ask));
        Assert.Equal("sofia-sql-style", Assert.Single(result.Plan!.New).Name);
        Assert.DoesNotContain("as you chose", Spectre.Console.Markup.Remove(SetupPresenter.NowAndLeft(result)));
    }

    // cli#336: setup shows what it is about to write before it writes anything, and asks once on a terminal without --yes.

    [Fact]
    public async Task On_a_terminal_setup_shows_its_plan_and_asks_before_it_writes_anything()
    {
        _signIn.Verification = SessionVerification.Verified;

        await Run(yes: false, canAsk: true);

        var (plan, ask) = Assert.Single(_plans);
        Assert.True(ask);
        Assert.Equal(["/harness/settings.json"], plan.Hooks);
        Assert.True(_calls.IndexOf("plan") < _calls.IndexOf("hooks"), string.Join(", ", _calls));
        Assert.True(_calls.IndexOf("hooks dry-run") < _calls.IndexOf("plan"), string.Join(", ", _calls));
    }

    [Fact]
    public async Task A_no_to_the_plan_writes_nothing_after_the_sign_in()
    {
        _signIn.Verification = SessionVerification.Verified;
        _planAnswer = PlanAnswer.No;

        var result = await Run(yes: false, canAsk: true, settingsFrom: "old-laptop");

        Assert.True(result.Declined);
        Assert.Equal([SetupStep.SignIn], result.Steps.Select(s => s.Step));
        Assert.DoesNotContain("hooks", _calls);
        Assert.DoesNotContain("pull", _calls);
        Assert.DoesNotContain("memories pull", _calls);
        Assert.Empty(_configuration.Plans.Applied);
        Assert.DoesNotContain("configs push", _configuration.Calls);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task With_yes_the_plan_is_printed_and_not_asked(bool yes, bool canAsk)
    {
        _signIn.Verification = SessionVerification.Verified;
        _planAnswer = PlanAnswer.No;

        var result = await Run(yes, canAsk);

        Assert.Equal([false], _plans.Select(p => p.Ask));
        Assert.False(result.Declined);
        Assert.Contains("hooks", _calls);
    }

    // cli#352. As configs pull and the deletes: with no one to ask, only --yes goes ahead. Council testers who only wanted to
    // sign in found hooks, skills and memory in their checkouts.
    [Fact]
    public async Task Without_yes_or_a_terminal_setup_signs_in_prints_the_plan_and_writes_nothing_else()
    {
        _signIn.Verification = SessionVerification.Verified;
        _planner.Writes.Add(new PlannedWrite(PlannedKind.Skill, "/repos/acme-web/.claude/skills", "acme-web", 1, 0));

        var result = await Run(yes: false, canAsk: false);

        Assert.Equal([false], _plans.Select(p => p.Ask));
        Assert.True(result.NeedsYes);
        Assert.False(result.Succeeded);
        Assert.Equal([SetupStep.SignIn], result.Steps.Select(s => s.Step));
        Assert.Equal(["check", "hooks dry-run", "plan"], _calls);
        Assert.DoesNotContain(_configuration.Calls, c => c != "configs others");
        Assert.Equal(1, SetupPresenter.Render(result));
        var (code, message) = SetupJson.Error(result, new HarnessCatalog([]), $"")!.Value;
        Assert.Equal("needs_yes", code);
        Assert.Contains("Add --yes to go ahead.", message);
    }

    [Fact]
    public async Task Without_yes_or_a_terminal_a_plan_that_writes_nothing_goes_ahead_as_on_a_terminal()
    {
        _signIn.Verification = SessionVerification.Verified;
        _hooks.Change = HookChange.Unchanged;

        var result = await Run(yes: false, canAsk: false);

        Assert.True(_plans[0].Plan.IsEmpty);
        Assert.False(result.NeedsYes);
        Assert.Contains(result.Steps, s => s.Step == SetupStep.Sessions);
    }

    [Fact]
    public async Task A_plan_that_writes_nothing_is_not_asked_about()
    {
        _signIn.Verification = SessionVerification.Verified;
        _hooks.Change = HookChange.Unchanged;

        await Run(yes: false, canAsk: true);

        Assert.Equal([false], _plans.Select(p => p.Ask));
        Assert.True(_plans[0].Plan.IsEmpty);
    }

    [Fact]
    public async Task The_plan_counts_what_comes_down_by_folder_from_the_planner()
    {
        _signIn.Verification = SessionVerification.Verified;
        _planner.Writes.Add(new PlannedWrite(PlannedKind.Skill, "/harness/skills", null, 5, 0));
        _planner.Writes.Add(new PlannedWrite(PlannedKind.Skill, "/repos/acme-web/.claude/skills", "acme-web", 1, 0));

        var result = await Run(yes: true);

        Assert.Equal(2, result.Plan!.Writes.Count);
        var text = string.Join('\n', SetupPresenter.PlanView(result.Plan).Lines(decorated: false, glyphs: false));
        Assert.Contains("Here is what setup will change on this machine.", text);
        Assert.Matches(@"\n  From the registry\n    5 skills +/harness/skills\n", text);
        Assert.Matches(@"\n  Into your checkout of acme-web\n    1 project skill +/repos/acme-web/.claude/skills\n", text);
        Assert.Matches(@"\n  Claude Code\n    capture hooks +/harness/settings.json\n", text);
        Assert.Contains("--settings-from NAME", text);
    }

    // cli#346: the one other machine's settings are a line of the plan, off, with their preview and the answer that turns them on.
    [Fact]
    public async Task The_plan_shows_the_offered_settings_off_with_their_preview_and_the_answer_that_brings_them()
    {
        _signIn.Verification = SessionVerification.Verified;
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "old-laptop", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));
        _configuration.Plans.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));

        var result = await Run(yes: false, canAsk: true);

        var text = string.Join('\n', SetupPresenter.PlanView(result.Plan!).Lines(decorated: false, glyphs: false));
        Assert.Contains("\n  Also bring settings from old-laptop: off (configuration, version 3)\n", text);
        Assert.Contains("\n      model", text);
        // What s means is on the question itself (council wave 6), not in a note above the preview.
        Assert.DoesNotContain("Answer s", text);
        Assert.DoesNotContain("--settings-from NAME", text);
        Assert.Empty(_configuration.Plans.Applied);
    }

    [Fact]
    public async Task Nothing_to_change_from_the_other_machine_is_not_offered()
    {
        _signIn.Verification = SessionVerification.Verified;
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "old-laptop", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));

        var result = await Run(yes: false, canAsk: true);

        Assert.False(result.Plan!.Offers);
        Assert.Contains("--settings-from NAME", string.Join('\n', SetupPresenter.PlanView(result.Plan).Lines(decorated: false, glyphs: false)));
    }

    // cli#346: every checkout setup found is in the plan, one with nothing to bring too.
    [Fact]
    public async Task The_plan_names_every_checkout_found_also_one_with_nothing_new()
    {
        _signIn.Verification = SessionVerification.Verified;
        _checkouts.Found.Add(new FoundCheckout("/repos/acme-web", Guid.NewGuid(), "acme-web"));
        _checkouts.Found.Add(new FoundCheckout("/repos/data-pipeline", Guid.NewGuid(), "data-pipeline"));
        _planner.Writes.Add(new PlannedWrite(PlannedKind.Skill, "/repos/acme-web/.claude/skills", "acme-web", 1, 0));

        var result = await Run(yes: true, projectStart: "/repos");

        var text = string.Join('\n', SetupPresenter.PlanView(result.Plan!).Lines(decorated: false, glyphs: false));
        Assert.Matches(@"\n  Into your checkout of acme-web\n    1 project skill +/repos/acme-web/.claude/skills\n", text);
        Assert.Matches(@"\n  Into your checkout of data-pipeline\n    nothing new +/repos/data-pipeline\n", text);
    }

    // cli#346: a failed setup --json carries .error.code, as the help tells scripts to read; the sign-in's own when it failed.
    [Fact]
    public async Task A_failed_setup_json_has_an_error_code_and_a_good_one_none()
    {
        _signIn.Failure = SignInFailure.Rejected;
        var refused = await Run(yes: true, token: "protostar_pat_bogus");
        Assert.Equal("invalid_token", SetupJson.Error(refused, new HarnessCatalog([]), $"protostar sessions push")?.Code);

        _signIn.Failure = SignInFailure.RegistryUnreachable;
        var down = await Run(yes: true, token: "protostar_pat_bogus");
        Assert.Equal("registry_unreachable", SetupJson.Error(down, new HarnessCatalog([]), $"protostar sessions push")?.Code);

        _signIn.Failure = SignInFailure.None;
        _signIn.Verification = SessionVerification.Verified;
        var fine = await Run(yes: true);
        Assert.True(fine.Succeeded);
        Assert.Null(SetupJson.Error(fine, new HarnessCatalog([]), $"protostar sessions push"));
    }

    // cli#346: sync run in a folder above the checkouts brings each its project's items, and says which it found.
    [Fact]
    public async Task Sync_in_a_folder_above_the_checkouts_finds_them_and_names_them()
    {
        _signIn.Verification = SessionVerification.Verified;
        _checkouts.Found.Add(new FoundCheckout("/repos/acme-web", Guid.NewGuid(), "acme-web"));
        _checkouts.Found.Add(new FoundCheckout("/repos/data-pipeline", Guid.NewGuid(), "data-pipeline"));

        var result = await Sync(projectStart: "/repos");

        var found = result.Steps.Single(s => s.Step == SetupStep.Checkouts);
        Assert.Equal(SetupOutcome.AlreadyDone, found.Outcome);
        Assert.Equal(["/repos"], Assert.Single(_checkouts.Roots));
        var line = Spectre.Console.Markup.Remove(string.Join('\n', SetupPresenter.StepLines(found, new HarnessCatalog([]), $"protostar sessions push", summaryFollows: true)));
        Assert.Contains("found 2 checkouts of your projects", line);
        Assert.Contains("acme-web", line);
        Assert.Contains("data-pipeline", line);
        Assert.Equal(["acme-web", "data-pipeline"], SyncJson.Step(found, new HarnessCatalog([]))["found"]!.AsArray().Select(c => c!["project"]!.GetValue<string>()));
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task Sync_in_a_checkout_looks_for_no_others()
    {
        _signIn.Verification = SessionVerification.Verified;
        _checkouts.StartIsCheckout = true;
        _checkouts.Found.Add(new FoundCheckout("/repos/data-pipeline", Guid.NewGuid(), "data-pipeline"));

        var result = await Sync(projectStart: "/repos/acme-web");

        Assert.DoesNotContain(result.Steps, s => s.Step == SetupStep.Checkouts);
        Assert.Empty(_checkouts.Roots);
    }

    // cli#336, S1: --settings-from brings another machine's settings in the same run.

    [Fact]
    public async Task Settings_from_with_yes_and_no_terminal_are_in_the_plan_and_applied()
    {
        _signIn.Verification = SessionVerification.Verified;
        _configuration.Plans.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));
        _configuration.Plans.Entries.Add(("env/NOTES", Protostar.Cli.Configurations.ApplyStep.Add, true));

        var result = await Run(yes: true, canAsk: false, settingsFrom: "old-laptop");

        Assert.Equal("old-laptop", result.Plan!.Settings!.Machine);
        var plan = string.Join('\n', SetupPresenter.PlanView(result.Plan).Lines(decorated: false, glyphs: false));
        Assert.Contains("Settings from old-laptop (configuration, version 3)", plan);
        Assert.Matches(@"\n  Settings from old-laptop \(configuration, version 3\)\n    2 to add, 2 already the same +/home/x/.claude/settings.json\n    To add\n      model\n", plan);
        Assert.DoesNotContain("settings/model", plan);
        Assert.Contains("settings/model", string.Join('\n', SetupPresenter.PlanView(result.Plan, verbose: true).Lines(decorated: false, glyphs: false)));
        Assert.Contains("tied to old-laptop", plan);
        var (keys, flagged, force) = Assert.Single(_configuration.Plans.Applied);
        Assert.Equal(["settings/model", "env/NOTES"], keys);
        Assert.True(flagged);
        Assert.False(force);
        Assert.True(_configuration.Calls.IndexOf("configs apply") < _configuration.Calls.IndexOf("configs push"));
        Assert.Equal(SetupOutcome.Done, result.Steps.Single(s => s.Step == SetupStep.Configuration).Outcome);
        Assert.Contains("Applied old-laptop's settings here, version 3: 2 added.", StepText(SetupStep.Configuration, summaryFollows: false));
        Assert.Null(result.Plan.Offer);
    }

    // cli#347, T5: what waits only for the claude command is skipped, amber, and setup still succeeds.

    [Fact]
    public async Task Settings_from_whose_servers_wait_for_the_claude_command_end_amber_and_succeed()
    {
        _signIn.Verification = SessionVerification.Verified;
        _configuration.Plans.Entries.Add(("settings/model", ApplyStep.Add, false));
        _configuration.Plans.Entries.Add(("mcp/fetch", ApplyStep.Add, false));
        _configuration.Plans.Outcome = key => key == "mcp/fetch"
            ? new ConfigurationWriteOutcome(key, false, ["claude mcp add-json --scope user fetch '{}'"], "no claude command was found") { Optional = true }
            : null;

        var result = await Run(yes: true, canAsk: false, settingsFrom: "old-laptop");

        Assert.Equal((SetupOutcome.Skipped, SetupSkip.NoClaudeCommand), Outcome(result, SetupStep.Configuration));
        Assert.True(result.Succeeded);
        var step = StepText(SetupStep.Configuration, summaryFollows: false);
        Assert.Contains("Configuration: done, except what needs `claude`. Applied old-laptop's settings here, version 3: 1 added.", step);
        Assert.Contains("Skipped: mcp/fetch: no claude command was found", step);
        Assert.DoesNotContain("Not applied", step);
        var (clean, lines) = SetupPresenter.Closing(result);
        Assert.False(clean);
        Assert.StartsWith($"{Theme.Warning}[{Theme.Warn}]Setup finished. Only what needs Claude Code's `claude` command was skipped.[/]", lines[0]);
        Assert.DoesNotContain("failed", string.Join('\n', lines));
        Assert.Contains("1 entry of old-laptop's settings (the `claude` command was not found)", Spectre.Console.Markup.Remove(lines[^1]));
    }

    [Fact]
    public async Task Settings_from_with_an_entry_that_failed_for_another_reason_still_fail_the_step()
    {
        _signIn.Verification = SessionVerification.Verified;
        _configuration.Plans.Entries.Add(("settings/model", ApplyStep.Add, false));
        _configuration.Plans.Entries.Add(("mcp/fetch", ApplyStep.Add, false));
        _configuration.Plans.Outcome = key => key == "mcp/fetch" ? new ConfigurationWriteOutcome(key, false, [], "claude exited with 1.") : null;

        var result = await Run(yes: true, canAsk: false, settingsFrom: "old-laptop");

        Assert.Equal((SetupOutcome.Failed, SetupSkip.None), Outcome(result, SetupStep.Configuration));
        Assert.False(result.Succeeded);
        Assert.Contains("Not applied: mcp/fetch: claude exited with 1.", StepText(SetupStep.Configuration, summaryFollows: false));
        Assert.Contains("Setup finished with 1 failed step.", Spectre.Console.Markup.Remove(SetupPresenter.Closing(result).Lines[0]));
    }

    [Fact]
    public async Task Settings_from_on_a_terminal_are_written_on_a_yes_to_the_plan_with_no_second_question()
    {
        _signIn.Verification = SessionVerification.Verified;
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "old-laptop", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));
        _configuration.Plans.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));

        var result = await Run(yes: false, canAsk: true, settingsFrom: "old-laptop");

        Assert.Equal([true], _plans.Select(p => p.Ask));
        Assert.Null(Assert.Single(_plans).Plan.Offer);
        Assert.Single(_configuration.Plans.Applied);
        Assert.Equal(SetupOutcome.Done, result.Steps.Single(s => s.Step == SetupStep.Configuration).Outcome);
    }

    [Fact]
    public async Task Settings_from_without_yes_or_a_terminal_are_shown_and_not_written()
    {
        _signIn.Verification = SessionVerification.Verified;
        _configuration.Plans.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));

        var result = await Run(yes: false, canAsk: false, settingsFrom: "old-laptop");

        Assert.Empty(_configuration.Plans.Applied);
        Assert.Equal("old-laptop", result.Plan!.Settings!.Machine);
        Assert.True(result.NeedsYes);
        Assert.Equal([SetupStep.SignIn], result.Steps.Select(s => s.Step));
    }

    [Fact]
    public async Task Settings_from_a_machine_the_registry_cannot_compare_fail_the_configuration_step()
    {
        _signIn.Verification = SessionVerification.Verified;
        _configuration.Plans.Refusal = new ConfigRefusal("not-found", "There is no machine named old-lapto.");

        var result = await Run(yes: true, settingsFrom: "old-lapto");

        Assert.Equal(SetupOutcome.Failed, result.Steps.Single(s => s.Step == SetupStep.Configuration).Outcome);
        Assert.Contains("Could not compare old-lapto's settings with this machine: There is no machine named old-lapto.", StepText(SetupStep.Configuration, summaryFollows: false));
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Setup_piped_without_settings_from_applies_no_settings_and_its_last_line_names_the_flag()
    {
        _signIn.Verification = SessionVerification.Verified;
        _configuration.Others.Add(new RemoteSnapshot(Guid.NewGuid(), "old-laptop", "linux", "claude-code", 4, "h", 13, 100, DateTimeOffset.UtcNow));
        _configuration.Plans.Entries.Add(("settings/model", Protostar.Cli.Configurations.ApplyStep.Add, false));

        var result = await Run(yes: true, canAsk: false);

        Assert.Empty(_configuration.Plans.Applied);
        Assert.Null(result.Plan!.Settings);
        Assert.Contains("1 other machine's setup in the registry, not applied here (`--settings-from NAME` brings a machine's)",
            Spectre.Console.Markup.Remove(SetupPresenter.NowAndLeft(result)));
    }

    [Fact]
    public async Task The_configuration_step_is_skipped_without_sign_in_or_without_Claude_Code()
    {
        _signIn.Verification = SessionVerification.Unreachable;
        var offline = await Run(yes: true);
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.RegistryUnreachable), Outcome(offline, SetupStep.Configuration));
        Assert.Empty(_configuration.Calls);

        _signIn.Verification = SessionVerification.Verified;
        _configuration.NoClaudeCode = true;
        var noClaude = await Run(yes: true);
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.NoHarness), Outcome(noClaude, SetupStep.Configuration));
    }

    [Fact]
    public async Task The_last_line_says_what_is_on_this_machine_and_what_was_left()
    {
        _mcp.Outcome = McpRegistrationOutcome.NoClaudeCommand;
        _memory.NotHere.Add(new MemoryPullAbsent(Guid.NewGuid(), "data-pipeline", 3));

        var result = await Run(yes: true);

        var last = Spectre.Console.Markup.Remove(SetupPresenter.Closing(result).Lines[^1]);
        Assert.Equal("On this machine now: 1 skill, 1 agent and the memory of repo from the registry. " +
            "Left: the MCP server (the `claude` command was not found); the memory of 1 project with no checkout here.", last);
    }

    [Fact]
    public void A_decision_in_a_found_checkout_says_where_to_settle_it()
    {
        var kept = new SkillPullEntry(Harness, "deploy", SkillPullStatus.LocalChanges, 1, "/repos/acme-web/.claude/skills/deploy", null, "acme-web");
        var step = new SetupStepResult(SetupStep.Skills, SetupOutcome.NeedsDecision)
        {
            Skills = new SkillPullRunResult(SkillPullRunFailure.None, null, new Uri(Registry), [kept]),
            SkillPush = new SkillPushRunResult(SkillPushRunFailure.None, null, new Uri(Registry), []),
            Checkouts = new CheckoutSearch(["/repos"], [new FoundCheckout("/repos/acme-web", Guid.NewGuid(), "acme-web")]),
        };

        var text = Spectre.Console.Markup.Remove(string.Join('\n', SetupPresenter.StepLines(step, new HarnessCatalog([]), $"protostar sessions push", summaryFollows: false)));

        Assert.Contains("deploy (acme-web): kept", text);
        Assert.Contains("\n    in /repos/acme-web:\n", text);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Setups_skills_line_counts_as_left_only_what_no_checkout_here_holds(bool inACheckout, bool left)
    {
        _signIn.Verification = SessionVerification.Verified;
        _skills.Others.Add(SkillPullStatus.OtherProject);
        _skills.InACheckout = inACheckout;

        await Run(yes: true, canAsk: false);

        Assert.Equal(left, StepText(SetupStep.Skills, summaryFollows: false).Contains("1 left for other projects' checkouts."));
    }

    private static (SetupOutcome, SetupSkip) Outcome(SetupResult result, SetupStep step) =>
        result.Steps.Single(s => s.Step == step) is var s ? (s.Outcome, s.Skip) : default;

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

    private async Task<SyncResult> Sync(string? projectStart = null, Func<IReadOnlyList<NewItem>, bool>? confirmNew = null)
    {
        _calls.Clear();
        _reported.Clear();
        var service = new SyncService(_signIn, Steps(), new HarnessCatalog(_harnesses), _clusters, _newItems, _checkouts);
        return await service.RunAsync(new SyncScope(Registry, "/harness", projectStart), _reported.Add, CancellationToken.None, confirmNew: confirmNew);
    }

    private async Task<SetupResult> Run(
        bool yes, bool canAsk = false, string? projectStart = null, string? token = null, string[]? projects = null, string? machineName = null, string? settingsFrom = null)
    {
        _calls.Clear();
        _reported.Clear();
        _plans.Clear();
        var service = new SetupService(_signIn, _hooks, Steps(), _sessions, _defaultRegistry, _mcp, _clusters, _checkouts, _configuration, _machine, _newItems, planner: _planner);
        var request = new SetupRequest(Registry, "/harness", new SignInOptions("dev", true, TimeSpan.FromMinutes(5)), yes, canAsk, projectStart)
        {
            Token = token,
            Projects = projects ?? [],
            MachineName = machineName,
            SettingsFrom = settingsFrom,
        };
        return await service.RunAsync(request, Interaction(), CancellationToken.None);
    }

    private SyncSteps Steps() => new(_push, _skills, _agentPush, _agentPull, _memory, _configurations, SessionOf.None, NoSyncState.Instance);

    private SetupInteraction Interaction() => new(
        _reported.Add,
        _ =>
        {
            _asked++;
            return _answer;
        },
        (_, sync) => sync(null))
    {
        ConfirmConfiguration = _ => _configurationAnswer,
        ShowPlan = (plan, ask) =>
        {
            _plans.Add((plan, ask));
            return ask ? _planAnswer : PlanAnswer.Yes;
        },
    };

    private sealed class FakePlanner : ISetupPlanner
    {
        public List<string> Calls { get; set; } = [];
        public List<PlannedWrite> Writes { get; } = [];

        public Task<IReadOnlyList<PlannedWrite>> PlanAsync(SyncScope scope, CancellationToken cancellationToken)
        {
            Calls.Add("plan");
            return Task.FromResult<IReadOnlyList<PlannedWrite>>([.. Writes]);
        }
    }

    private sealed class FakeNewItems : INewItemFinder
    {
        public List<NewItem> Items { get; } = [];

        public List<NewItem> Declined { get; } = [];

        public Task<IReadOnlyList<NewItem>> FindAsync(SyncScope scope, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<NewItem>>([.. Items]);

        public void Decline(SyncScope scope, IReadOnlyList<NewItem> items) => Declined.AddRange(items);
    }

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

        /// <summary>The access token a token sign-in is given, and whether the token it names is read-only.</summary>
        public string? GivenToken { get; private set; }
        public bool GivenReadOnly { get; set; }

        public Task<SignInResult> SignInWithTokenAsync(Uri registry, string value, CancellationToken cancellationToken)
        {
            Calls.Add("token sign-in");
            GivenToken = value;
            var token = new AccessTokenInfo { Name = "laptop", ReadOnly = GivenReadOnly };
            return Task.FromResult(new SignInResult(Failure, null, registry, "dev") { Token = Failure == SignInFailure.None ? token : null });
        }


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
            Calls.Add(opts.DryRun ? "hooks dry-run" : "hooks");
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

        /// <summary>Marks every entry in <see cref="Others"/> as already in a checkout on this machine.</summary>
        public bool InACheckout { get; set; }

        public Task<SkillRemoteResult> CompareAsync(SkillRemoteRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SkillPullRunResult> DismissAsync(SkillPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>Marks the "greet" entry as dismissed (`skills dismiss`).</summary>
        public bool Dismissed { get; set; }

        /// <summary>Every pull asked for, in order.</summary>
        public List<SkillPullRequest> Requests { get; } = [];

        /// <summary>Project skills, by the project name, each pull reports: installed into a checkout of it, or elsewhere.</summary>
        public Dictionary<string, string> ProjectSkills { get; } = [];

        public Task<SkillPullRunResult> PullAsync(SkillPullRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("pull");
            Requests.Add(request);
            Assert.Empty(request.Names);
            Assert.False(request.Force);
            var registry = new Uri(Registry);
            // A checkout's folder ends in its project's name here, as /repos/acme-web is acme-web.
            var here = request.ProjectStart is { } start ? Path.GetFileName(start) : null;
            return Task.FromResult(Failure != SkillPullRunFailure.None
                ? SkillPullRunResult.Fail(Failure, null, registry)
                : new SkillPullRunResult(SkillPullRunFailure.None, null, registry,
                [
                    new SkillPullEntry(Harness, "greet", Status, 1, "/harness/skills/greet", null, Dismissed: Dismissed),
                    .. Others.Select((status, i) => new SkillPullEntry(Harness, $"other{i}", status, 1, $"/harness/skills/other{i}", null, InACheckout: InACheckout)),
                    .. ProjectSkills.Select(p => p.Key == here
                        ? new SkillPullEntry(Harness, p.Value, SkillPullStatus.Installed, 1, $"{request.ProjectStart}/.claude/skills/{p.Value}", null, p.Key)
                        : new SkillPullEntry(Harness, p.Value, SkillPullStatus.OtherProject, 1, $"/harness/skills/{p.Value}", null, p.Key)),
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

        public Task<MemoryMoveResult> MoveAsync(MemoryMoveRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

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

    private sealed class FakeCheckouts : ICheckoutFinder
    {
        public List<FoundCheckout> Found { get; } = [];
        public string? Error { get; set; }
        public List<IReadOnlyList<string>> Roots { get; } = [];

        /// <summary>Whether the folder sync runs in is in a checkout, so nothing is looked for below it.</summary>
        public bool StartIsCheckout { get; set; }

        public Task<CheckoutSearch> FindAsync(Uri registry, IReadOnlyList<string> roots, string? start, CancellationToken cancellationToken)
        {
            Roots.Add(roots);
            return Task.FromResult(new CheckoutSearch(roots, Found, Error));
        }

        public async Task<CheckoutSearch?> FindBelowAsync(Uri registry, string folder, CancellationToken cancellationToken) =>
            StartIsCheckout ? null : await FindAsync(registry, [folder], null, cancellationToken);
    }

    private sealed class FakeConfiguration : IConfigurationService
    {
        public List<string> Calls { get; } = [];
        public bool Created { get; set; } = true;
        public bool NoClaudeCode { get; set; }
        public List<RemoteSnapshot> Others { get; } = [];

        public Task<ConfigRun<ConfigPush>> PushAsync(string? registry, string? harnessHome, CancellationToken cancellationToken)
        {
            Calls.Add("configs push");
            var url = new Uri(Registry);
            return Task.FromResult(NoClaudeCode
                ? new ConfigRun<ConfigPush>(null, false, SessionSyncFailure.None, null, null, new ConfigRefusal(ConfigurationService.NoHarness, "Claude Code was not found."))
                : new ConfigRun<ConfigPush>(new ConfigPush(true, Created, 3, 12, [], [], new MachineInfo(Guid.NewGuid(), "this", "linux"), []), true, SessionSyncFailure.None, null, url, null));
        }

        /// <summary>The named configurations; <c>null</c> for a registry from before them.</summary>
        public List<RemoteConfiguration>? Named { get; set; } = [];

        public Task<ConfigRun<ConfigListing>> OtherSetupsAsync(string? registry, CancellationToken cancellationToken)
        {
            Calls.Add("configs others");
            var listing = new ConfigListing(Others, Named is null ? null : new ConfigurationList(Named, []));
            return Task.FromResult(new ConfigRun<ConfigListing>(listing, true, SessionSyncFailure.None, null, new Uri(Registry), null));
        }

        public bool Changed(string? registry, string? harnessHome) => true;
        public Task<ConfigRun<IReadOnlyList<RemoteSnapshot>>> ListAsync(string? registry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<SnapshotContent>> ShowAsync(string? registry, string machine, int? version, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<RemoteSnapshot>> FindAsync(string? registry, string machine, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<ConfigDiff>> DiffAsync(string? registry, string? harnessHome, IReadOnlyList<ConfigSide> sides, CancellationToken cancellationToken) => throw new NotSupportedException();
        /// <summary>Plans and applies another machine's setup, as setup's offer does.</summary>
        public FakeConfigurations Plans { get; } = new();

        public Task<ConfigRun<PullPlan>> PlanPullAsync(string? registry, string? harnessHome, ConfigSide source, CancellationToken cancellationToken)
        {
            Calls.Add($"configs plan {source.Machine}");
            return Plans.PlanPullAsync(registry, harnessHome, source, cancellationToken);
        }

        public ConfigPulled ApplyPull(PullPlan plan, bool force, bool flagged)
        {
            Calls.Add("configs apply");
            return Plans.ApplyPull(plan, force, flagged);
        }
        public SecretsFound? FindSecrets(string? harnessHome) => throw new NotSupportedException();
        public SecretsWritten WriteSecrets(SecretsFound found, IReadOnlyDictionary<string, string> values) => throw new NotSupportedException();
        public Task<ConfigRun<ConfigListing>> ListAllAsync(string? registry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<ConfigurationContent>> ShowConfigurationAsync(string? registry, string name, int? version, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<RemoteConfiguration>> FindConfigurationAsync(string? registry, string name, CancellationToken cancellationToken, bool write = false) => throw new NotSupportedException();
        public Task<ConfigRun<ConfigSaved>> CreateAsync(string? registry, string name, string? fromMachine, byte[]? document, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<ConfigurationDraft>> StartEditAsync(string? registry, string name, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<ConfigSaved>> FinishEditAsync(string? registry, ConfigurationDraft draft, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<bool>> RenameAsync(string? registry, string name, string newName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<bool>> DeleteConfigurationAsync(string? registry, string name, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigRun<bool>> DeleteAsync(string? registry, Guid machineId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeMachine : IMachineIdentity
    {
        public List<string> Renames { get; } = [];

        public MachineInfo Get() => new(Guid.Parse("11111111-2222-3333-4444-555555555555"), "host", "linux");

        public bool IsRegisteredWith(Uri registry) => true;

        public void MarkRegistered(Uri registry)
        {
        }

        public void ForgetRegistration(Uri registry) => throw new NotSupportedException();

        public void Rename(string name) => Renames.Add(name);
    }
}
