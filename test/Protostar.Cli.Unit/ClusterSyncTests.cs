using System.Security.Cryptography;
using System.Text;
using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Setup;
using Protostar.Cli.Skills;
using Protostar.Cli.Sync;
using Spectre.Console;
using Xunit;
using static Protostar.Cli.Unit.SkillPushServiceTests;

namespace Protostar.Cli.Unit;

/// <summary>
/// <c>protostar sync NAME</c> end to end but for the network: the real steps, push and pull services and discovery in a temp
/// harness home, against in-memory registries. Memory has its own tests in <see cref="MemorySyncTests"/>.
/// </summary>
public sealed class ClusterSyncTests : IDisposable
{
    private const string RegistryUrl = "https://registry.test";
    private static readonly Uri Registry = new(RegistryUrl);
    private readonly string _root = Path.GetFullPath(Directory.CreateTempSubdirectory("pstar-cluster-").FullName);
    private readonly FakeRegistryApi _skills = new();
    private readonly FakeAgentApi _agents = new();
    private readonly FakeLedger _skillLedger = new();
    private readonly AgentPushTests.FakeAgentLedger _agentLedger = new();
    private readonly FakeProjects _projects = new() { ByFolder = true };
    private readonly Clusters _clusters = new();
    private readonly Store _store = new();
    private readonly SignedIn _signIn = new();
    private readonly FakeConfigurations _configurations = new();
    private ISyncStateAnswers _answers;

    public ClusterSyncTests()
    {
        _answers = ModelSyncState.Of(_skills, _agents, _skillLedger, _agentLedger);
        Directory.CreateDirectory(Home);
        PublishSkill("brew");
        PublishSkill("secret");
        _agents.Publish(null, "reviewer.md", "reviewer", "v1");
        _agents.Publish(null, "other.md", "other", "v1");
        _clusters.Add("laptop", skills: ["brew"], agents: ["reviewer"]);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Home => Path.Combine(_root, "home", ".claude");

    private string Repo => Path.Combine(_root, "repo");

    private Guid RepoProject => FakeRegistryApi.ProjectIdOf(ProjectFacts.NotGit(Repo, Repo));

    [Fact]
    public async Task Only_members_come_down_and_what_was_here_is_left_alone_and_counted_once()
    {
        WriteSkill("mine", "x");
        WriteAgent("bot", "x");

        var first = await Sync("laptop");
        var second = await Sync();

        Assert.True(first.Succeeded);
        Assert.Equal(["agents/bot.md", "agents/reviewer.md", "skills/brew/SKILL.md", "skills/mine/SKILL.md"], Files());
        Assert.Empty(_skills.Pushed);
        Assert.Empty(_agents.Pushed);
        Assert.Equal((1, 1), first.Cluster!.LeftAlone);
        Assert.Contains("Left alone: 1 skill and 1 agent that were here already", Summary(first));
        Assert.Contains("This machine now keeps to the cluster laptop: this sync and every later sync, setup and hook bring only what is in it. To sync everything again:\n    `protostar sync --all --registry https://registry.test`\n", Summary(first));
        Assert.False(second.Cluster!.TakenOn);
        Assert.Equal((0, 0), second.Cluster!.LeftAlone);
        Assert.Equal("Nothing to do. This machine is level with the cluster laptop (https://registry.test).", Summary(second));
    }

    [Fact]
    public async Task A_member_edited_here_is_pushed_and_something_new_is_backed_up_with_the_command_once()
    {
        await Sync("laptop");
        WriteSkill("brew", "edited");
        WriteSkill("fresh", "x");
        WriteAgent("helper", "x");

        var first = await Sync();
        var second = await Sync();

        Assert.Equal(["brew", "fresh"], _skills.Pushed.Select(p => p.Name).Order());
        Assert.Equal("helper.md", Assert.Single(_agents.Pushed).Path);
        Assert.Contains("`protostar clusters add laptop skill:fresh agent:helper --registry https://registry.test`", Summary(first));
        Assert.DoesNotContain("clusters add", Summary(second));
    }

    [Fact]
    public async Task All_forgets_the_cluster_and_brings_the_rest()
    {
        WriteAgent("bot", "x");
        await Sync("laptop");

        var result = await Sync(all: true);

        Assert.Null(_store.Stored.Cluster);
        Assert.Null(result.Cluster);
        Assert.Contains("no longer keeps to the cluster laptop", Summary(result));
        Assert.Contains("agents/other.md", Files());
        Assert.Contains("skills/secret/SKILL.md", Files());
        Assert.Equal("bot.md", Assert.Single(_agents.Pushed).Path);
    }

    [Fact]
    public async Task Switching_clusters_decides_again_what_is_left_alone()
    {
        _clusters.Add("server", agents: ["other"]);
        await Sync("laptop");

        var result = await Sync("server");
        File.AppendAllText(Agent("reviewer"), "edited");
        await Sync();

        Assert.Equal((1, 1), result.Cluster!.LeftAlone);
        Assert.True(File.Exists(Agent("other")));
        Assert.Empty(_agents.Pushed);
    }

    [Fact]
    public async Task An_unknown_cluster_changes_neither_the_machine_nor_what_is_remembered()
    {
        await Sync("laptop");
        var remembered = _store.Stored;
        WriteAgent("helper", "x");

        var result = await Sync("nope");

        Assert.Equal(SyncStop.NoCluster, result.Stop);
        Assert.False(result.Succeeded);
        Assert.Same(remembered, _store.Stored);
        Assert.Empty(_agents.Pushed);
    }

    [Fact]
    public async Task A_registry_too_old_for_clusters_stops_before_anything_is_remembered()
    {
        _clusters.TooOld = true;
        WriteAgent("helper", "x");

        var result = await Sync("laptop");

        Assert.Equal("too old", result.ClusterProblem!.Message);
        Assert.Null(_store.Stored.Cluster);
        Assert.Equal(["agents/helper.md"], Files());
        Assert.Empty(_agents.Pushed);
    }

    [Fact]
    public async Task A_deleted_cluster_stops_the_sync_and_the_hooks_and_never_means_everything()
    {
        await Sync("laptop");
        _clusters.All.Clear();
        WriteAgent("helper", "x");
        WriteSkill("brew", "edited");

        var sync = await Sync();
        var agents = await HookAgents();
        var skill = await HookSkill("brew");

        Assert.Equal(["protostar sync OTHER --registry https://registry.test", "protostar sync --all --registry https://registry.test"], sync.ClusterProblem!.Ways.Select(w => w.Command));
        Assert.Equal(AgentPushRunFailure.NoCluster, agents.Failure);
        Assert.Contains("`protostar sync --all`", agents.Detail);
        Assert.Equal(SkillPushRunFailure.NoCluster, skill.Failure);
        Assert.Empty(_agents.Pushed);
        Assert.Empty(_skills.Pushed);
        Assert.NotNull(_store.Stored.Cluster);
    }

    [Fact]
    public async Task A_record_that_cannot_be_read_or_written_stops_the_sync_rather_than_syncing_everything()
    {
        _store.Broken = true;
        Assert.Equal(SyncStop.NoCluster, (await Sync("laptop")).Stop);

        _store.Broken = false;
        _store.Stored = new StoredCluster(null, Readable: false);
        Assert.Equal(SyncStop.NoCluster, (await Sync()).Stop);
        WriteAgent("helper", "x");
        Assert.Equal(AgentPushRunFailure.NoCluster, (await HookAgents()).Failure);
        Assert.Equal(["agents/helper.md"], Files());

        Assert.True((await Sync("laptop")).Succeeded);
    }

    [Fact]
    public async Task A_renamed_cluster_is_followed()
    {
        await Sync("laptop");
        _clusters.All[0] = _clusters.All[0] with { Name = "rig" };

        var result = await Sync();

        Assert.Equal("rig", result.Cluster!.Name);
        Assert.Equal("rig", _store.Stored.Cluster!.Name);
    }

    [Fact]
    public async Task An_empty_cluster_brings_nothing_and_is_not_an_error()
    {
        _clusters.Add("empty");

        var result = await Sync("empty");

        Assert.True(result.Succeeded);
        Assert.Contains("The cluster is empty", Summary(result));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task A_member_taken_out_stays_here_is_named_once_and_is_no_longer_pushed()
    {
        await Sync("laptop");
        _clusters.All[0] = _clusters.All[0] with { Agents = [] };

        var first = await Sync();
        File.AppendAllText(Agent("reviewer"), "edited");
        var second = await Sync();

        Assert.Contains("Taken out of the cluster: agent reviewer.", Summary(first));
        Assert.DoesNotContain("reviewer", Summary(second));
        Assert.True(File.Exists(Agent("reviewer")));
        Assert.Empty(_agents.Pushed);
        Assert.Empty((await HookAgents()).Entries);
    }

    [Fact]
    public async Task A_hook_does_not_push_a_member_taken_out_since_the_last_sync()
    {
        await Sync("laptop");
        _clusters.All[0] = _clusters.All[0] with { Agents = [] };
        File.AppendAllText(Agent("reviewer"), "edited");

        var result = await HookAgents();

        Assert.Equal((AgentPushRunFailure.None, 0), (result.Failure, result.Entries.Count));
        Assert.Empty(_agents.Pushed);
    }

    [Fact]
    public async Task A_member_renamed_in_the_registry_is_renamed_here_also_when_the_cluster_is_taken_on_after()
    {
        await Sync(all: true);
        _agents.Rename(null, "reviewer", "critic");
        _clusters.All[0] = _clusters.All[0] with { Agents = [_clusters.All[0].Agents[0] with { Name = "critic" }] };

        var result = await Sync("laptop");

        Assert.Equal((1, 1), result.Cluster!.LeftAlone);
        Assert.Contains("name: critic", string.Join('\n', Directory.GetFiles(Path.Combine(Home, "agents")).Select(File.ReadAllText)));
        Assert.DoesNotContain(_store.Stored.Cluster!.LeftAlone, p => p.Contains("critic") || p.Contains("reviewer"));
    }

    [Fact]
    public async Task A_member_deleted_in_the_registry_is_the_usual_decision_not_something_taken_out()
    {
        await Sync("laptop");
        _agents.Delete(null, "reviewer");
        _clusters.All[0] = _clusters.All[0] with { Agents = [] };

        var result = await Sync();

        Assert.Empty(result.Cluster!.TakenOut);
        Assert.Equal(AgentPullStatus.RemovedInRegistry, Assert.Single(result.Steps.SelectMany(s => s.AgentDecisions)).Status);
    }

    [Fact]
    public async Task A_project_outside_the_cluster_is_neither_pushed_nor_pulled_and_one_inside_is()
    {
        WriteProjectAgent("local");
        _agents.Publish(RepoProject, "shared.md", "shared", "v1");

        var outside = await Sync("laptop", Repo);
        var hook = await HookAgents(Repo);

        Assert.Empty(_agents.Pushed);
        Assert.DoesNotContain(hook.Entries, e => e.Agent.Scope == AgentScope.Project);
        Assert.False(File.Exists(Path.Combine(Repo, ".claude", "agents", "shared.md")));
        Assert.Contains("This folder's project, repo, is not in the cluster", Summary(outside));
        Assert.Contains("`protostar clusters add laptop project:. --registry https://registry.test`", Summary(outside));

        _clusters.All[0] = _clusters.All[0] with { Projects = [new RemoteClusterMember(RepoProject, "repo")] };
        var inside = await Sync(project: Repo);

        Assert.Null(inside.Cluster!.Outside);
        Assert.Equal("local.md", Assert.Single(_agents.Pushed).Path);
        Assert.True(File.Exists(Path.Combine(Repo, ".claude", "agents", "shared.md")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task With_or_without_coverage_a_project_outside_the_cluster_is_left_and_one_inside_comes_down_and_coverage_is_asked_once_per_sync(bool covers)
    {
        _clusters.Covers = covers;
        WriteProjectAgent("local");
        _agents.Publish(RepoProject, "shared.md", "shared", "v1");
        _clusters.ProjectItems.Add((ClusterItemKind.Agent, "shared", RepoProject));

        var outside = await Sync("laptop", Repo);

        Assert.Empty(_agents.Pushed);
        Assert.False(File.Exists(Path.Combine(Repo, ".claude", "agents", "shared.md")));
        Assert.Contains("This folder's project, repo, is not in the cluster", Summary(outside));

        _clusters.All[0] = _clusters.All[0] with { Projects = [new RemoteClusterMember(RepoProject, "repo")] };
        var inside = await Sync(project: Repo);

        Assert.Null(inside.Cluster!.Outside);
        Assert.Equal("local.md", Assert.Single(_agents.Pushed).Path);
        Assert.True(File.Exists(Path.Combine(Repo, ".claude", "agents", "shared.md")));
        Assert.Equal(covers ? 2 : 0, _clusters.CoverageAsked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_registry_that_answers_coverage_decides_membership_rather_than_the_remembered_record(bool covers)
    {
        _clusters.Covers = covers;
        _agents.Publish(RepoProject, "shared.md", "shared", "v1");
        _clusters.ProjectItems.Add((ClusterItemKind.Agent, "shared", RepoProject));
        _clusters.All[0] = _clusters.All[0] with { Projects = [new RemoteClusterMember(RepoProject, "repo")] };
        // The registry says the project, and the agent reviewer, are not covered, though the cluster lists them.
        _clusters.Change = c => c with { Projects = [], Agents = [.. c.Agents.Where(a => a.ProjectId is not null && a.ProjectId != RepoProject)] };

        await Sync("laptop", Repo);

        Assert.Equal(!covers, File.Exists(Path.Combine(Repo, ".claude", "agents", "shared.md")));
        Assert.Equal(!covers, File.Exists(Agent("reviewer")));
        Assert.True(File.Exists(Path.Combine(Home, "skills", "brew", "SKILL.md")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hook_does_not_push_a_member_taken_out_since_the_last_sync_with_or_without_coverage(bool covers)
    {
        _clusters.Covers = covers;
        await Sync("laptop");
        _clusters.All[0] = _clusters.All[0] with { Agents = [] };
        File.AppendAllText(Agent("reviewer"), "edited");

        var result = await HookAgents();

        Assert.Equal((AgentPushRunFailure.None, 0), (result.Failure, result.Entries.Count));
        Assert.Empty(_agents.Pushed);
    }

    [Fact]
    public async Task The_configuration_applied_is_the_one_the_coverage_names_when_the_registry_answers_it()
    {
        _clusters.Covers = true;
        _clusters.Add("containers", skills: ["brew"], configuration: "global");
        _clusters.Change = c => c with { Configuration = new RemoteClusterMember(Guid.NewGuid(), "work") };
        _configurations.Entries.Add(("settings/model", ApplyStep.Change, false));
        var asked = new List<string>();

        await Sync("containers", ask: plan =>
        {
            asked.Add(plan.Source.Name);
            return PullAnswer.Write;
        });

        Assert.Equal(["work"], asked);
    }

    [Fact]
    public async Task A_projects_item_with_a_members_name_is_not_the_member()
    {
        _agents.Publish(RepoProject, "reviewer.md", "reviewer", "the project's own");
        Directory.CreateDirectory(Repo);

        await Sync("laptop", Repo);

        Assert.True(File.Exists(Agent("reviewer")));
        Assert.False(Directory.Exists(Path.Combine(Repo, ".claude", "agents")));
    }

    [Fact]
    public async Task A_hook_backs_up_what_is_new_and_a_member_but_nothing_that_was_here_before()
    {
        WriteAgent("bot", "x");
        WriteSkill("mine", "x");
        await Sync("laptop");
        File.AppendAllText(Agent("bot"), "edited");
        File.AppendAllText(Agent("reviewer"), "edited");
        WriteAgent("helper", "x");

        var agents = await HookAgents();
        var mine = await HookSkill("mine");

        Assert.Equal(["helper", "reviewer"], agents.Entries.Select(e => e.Agent.Name).Order());
        Assert.Empty(mine.Entries);
        Assert.Empty(_skills.Pushed);
        Assert.Contains("clusters add laptop agent:helper", Summary(await Sync()));
    }

    [Fact]
    public async Task A_hook_with_nothing_changed_asks_the_registry_nothing_and_starts_no_push_for_what_is_left_alone()
    {
        WriteAgent("bot", "x");
        await Sync("laptop");
        var background = new SessionCaptureTests.FakeBackground();
        _clusters.Asked = 0;

        await HookSkill("brew");
        await new CaptureService(SkillPush(), background, AgentPush(), new FakeClusterChoice { Hook = Choice().ForHook(RegistryUrl) }, SessionCaptureTests.FakeConfiguration.Of())
            .HandleAsync("SessionEnd", "{}", CancellationToken.None);

        Assert.Equal(0, _clusters.Asked);
        Assert.Empty(background.AgentsStarted);
    }

    [Fact]
    public async Task With_a_read_only_token_the_cluster_is_remembered_and_nothing_is_uploaded()
    {
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };
        WriteAgent("bot", "x");

        var first = await Sync("laptop");
        WriteAgent("helper", "x");
        var second = await Sync();

        Assert.Contains("nothing was uploaded, because the access token in use is read-only", Summary(first), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("laptop", second.Cluster!.Name);
        Assert.DoesNotContain("helper", Summary(second));
        Assert.Empty(_agents.Pushed);
    }

    // ── the cluster's configuration (cli#215) ──────────────────────────────────────

    [Fact]
    public async Task A_cluster_with_a_configuration_applies_it_last_after_its_preview()
    {
        _clusters.Add("containers", skills: ["brew"], configuration: "global");
        _configurations.Entries.Add(("settings/model", ApplyStep.Change, false));
        var asked = new List<string>();

        var result = await Sync("containers", ask: plan =>
        {
            asked.Add(plan.Source.Name);
            return PullAnswer.Write;
        });

        Assert.True(result.Succeeded);
        Assert.Equal(["global"], asked);
        // Then the backup of this machine's setup, so the snapshot records what was applied.
        Assert.Equal([SetupStep.ClusterConfiguration, SetupStep.Configuration], result.Steps.TakeLast(2).Select(s => s.Step));
        Assert.Equal(SetupOutcome.Done, result.Steps[^2].Outcome);
        Assert.Equal(1, _configurations.BackedUp);
        Assert.Equal(["settings/model"], Assert.Single(_configurations.Applied).Keys);
        Assert.False(_configurations.Applied[0].Force);
        Assert.Contains("1 skill and 1 configuration entry came down.", Summary(result));
    }

    [Fact]
    public async Task A_configuration_whose_servers_wait_for_the_claude_command_is_left_out_not_failed()
    {
        _clusters.Add("containers", configuration: "global");
        _configurations.Entries.AddRange([("settings/model", ApplyStep.Change, false), ("mcp/fetch", ApplyStep.Add, false)]);
        _configurations.Outcome = key => key == "mcp/fetch" ? new ConfigurationWriteOutcome(key, false, [], "no claude command was found") { Optional = true } : null;

        var result = await Sync("containers", ask: _ => PullAnswer.Write);

        Assert.True(result.Succeeded);
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.NoClaudeCommand), (result.Steps[^2].Outcome, result.Steps[^2].Skip));
        var summary = Summary(result);
        Assert.Contains("1 entry of the configuration global needs Claude Code's `claude` command. Install Claude Code, then run `protostar sync` again.", summary);
        Assert.Contains("Synced, except for what was left out.", summary);
        Assert.DoesNotContain("Failed", summary);
    }

    [Fact]
    public async Task Without_a_terminal_and_without_yes_nothing_is_written_and_the_sync_exits_with_a_decision()
    {
        _clusters.Add("containers", configuration: "global");
        _configurations.Entries.Add(("settings/model", ApplyStep.Add, false));

        var result = await Sync("containers", ask: _ => PullAnswer.NoTerminal);

        Assert.False(result.Succeeded);
        Assert.Empty(_configurations.Applied);
        Assert.Equal(SetupOutcome.NeedsDecision, result.Steps[^2].Outcome);
        var summary = Summary(result);
        Assert.Contains("Configuration global: 1 change to this machine not written, as there is no terminal to ask on.", summary);
        Assert.Contains("protostar configs pull global --yes", summary);
    }

    [Fact]
    public async Task Entries_tied_to_another_machine_are_written_only_when_the_answer_says_so()
    {
        _clusters.Add("containers", configuration: "global");
        _configurations.Entries.AddRange([("settings/model", ApplyStep.Add, false), ("hooks/Stop/0", ApplyStep.Add, true)]);

        var result = await Sync("containers", ask: _ => PullAnswer.WriteUntied);

        Assert.True(result.Succeeded);
        Assert.Equal(["settings/model"], Assert.Single(_configurations.Applied).Keys);
    }

    [Fact]
    public async Task Declining_writes_nothing_and_is_said_as_left_out()
    {
        _clusters.Add("containers", configuration: "global");
        _configurations.Entries.Add(("settings/model", ApplyStep.Add, false));

        var result = await Sync("containers", ask: _ => PullAnswer.Declined);

        Assert.Empty(_configurations.Applied);
        Assert.Contains("Configuration: you chose not to apply global, so it was not written.", Summary(result));
    }

    [Fact]
    public async Task A_conflict_is_never_forced_and_is_left_as_a_decision_without_asking()
    {
        _clusters.Add("containers", configuration: "global");
        _configurations.Entries.Add(("settings/model", ApplyStep.Conflict, false));
        var asked = 0;

        var result = await Sync("containers", ask: _ => { asked++; return PullAnswer.Write; });

        Assert.Equal(0, asked);
        Assert.Empty(_configurations.Applied);
        Assert.Equal(SetupOutcome.NeedsDecision, result.Steps[^2].Outcome);
        Assert.Contains("protostar configs pull global --force", Summary(result));
    }

    [Fact]
    public async Task Nothing_to_change_asks_nothing()
    {
        _clusters.Add("containers", configuration: "global");

        var result = await Sync("containers", ask: _ => throw new InvalidOperationException("asked"));

        Assert.True(result.Succeeded);
        Assert.Equal(SetupOutcome.AlreadyDone, result.Steps[^2].Outcome);
    }

    [Fact]
    public async Task Plain_sync_and_a_cluster_without_a_configuration_apply_none()
    {
        _configurations.Entries.Add(("settings/model", ApplyStep.Add, false));

        var everything = await Sync();
        var laptop = await Sync("laptop");

        Assert.Empty(_configurations.Planned);
        Assert.DoesNotContain(everything.Steps.Concat(laptop.Steps), s => s.Step == SetupStep.ClusterConfiguration);
    }

    [Fact]
    public async Task A_configuration_taken_out_of_the_cluster_or_deleted_is_named_once_and_no_longer_applied()
    {
        _clusters.Add("containers", configuration: "global");
        await Sync("containers");
        var cluster = _clusters.All.Single(c => c.Name == "containers");
        _clusters.All[_clusters.All.IndexOf(cluster)] = cluster with { Configurations = [] };

        var second = await Sync();
        var third = await Sync();

        Assert.Equal(["global"], _configurations.Planned);
        Assert.Contains("Taken out of the cluster: configuration global. What is here stays, and is no longer synced.", Summary(second));
        Assert.DoesNotContain("Taken out", Summary(third));
    }

    [Fact]
    public async Task A_renamed_configuration_is_applied_under_its_new_name()
    {
        _clusters.Add("containers", configuration: "global");
        await Sync("containers");
        var cluster = _clusters.All.Single(c => c.Name == "containers");
        _clusters.All[_clusters.All.IndexOf(cluster)] = cluster with { Configurations = [cluster.Configurations[0] with { Name = "base" }] };

        var second = await Sync();

        Assert.Equal(["global", "base"], _configurations.Planned);
        Assert.DoesNotContain("Taken out", Summary(second));
    }

    [Fact]
    public async Task With_json_nothing_is_shown_and_the_step_names_what_was_written_or_left_as_a_decision()
    {
        _clusters.Add("containers", configuration: "global");
        _configurations.Entries.Add(("settings/model", ApplyStep.Add, false));

        var unasked = await Sync("containers", ask: ConfigurationPresenter.AskForCluster(yes: false, inputRedirected: true, json: true));
        var applied = await Sync("containers", ask: ConfigurationPresenter.AskForCluster(yes: true, inputRedirected: true, json: true));

        var decision = SyncJson.Object(unasked, Catalog)["decisions"]!.AsArray().Single()!;
        Assert.Equal("configurationNotApplied", (string?)decision["type"]);
        Assert.Equal("global", (string?)decision["configuration"]);
        var step = SyncJson.Object(applied, Catalog)["steps"]!.AsArray().Single(s => (string?)s!["step"] == "clusterConfiguration")!;
        Assert.Equal(["settings/model"], step["written"]!.AsArray().Select(k => (string?)k));
    }

    [Fact]
    public async Task With_a_read_only_token_the_configuration_is_still_applied()
    {
        _signIn.Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true };
        _clusters.Add("containers", configuration: "global");
        _configurations.Entries.Add(("settings/model", ApplyStep.Add, false));

        var result = await Sync("containers", ask: _ => PullAnswer.Write);

        Assert.True(result.Succeeded);
        Assert.Single(_configurations.Applied);
    }

    [Fact]
    public async Task With_a_registry_that_decides_sync_state_each_sync_asks_it_once_for_skills_and_agents_together()
    {
        var registry = new FakeSyncStateApi
        {
            Answer = q => q.BaseVersion == 0 ? new SyncStateAnswer(RegistrySyncState.NotInRegistry, null) : new SyncStateAnswer(RegistrySyncState.UpToDate, false),
        };
        _answers = new SyncStateAnswers(registry);
        WriteSkill("mine", "x");
        WriteAgent("bot", "x");

        var first = await Sync();
        var afterFirst = registry.Requests.Count;
        var second = await Sync();

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.Equal((1, 2), (afterFirst, registry.Requests.Count));
        Assert.Equal([(SyncItemKind.Skill, "mine"), (SyncItemKind.Agent, "bot")], registry.Requests[0].Select(q => (q.Kind, q.Name)).Order().ToArray());
        Assert.Equal(
            [(SyncItemKind.Skill, "brew"), (SyncItemKind.Skill, "secret"), (SyncItemKind.Agent, "other"), (SyncItemKind.Agent, "reviewer")],
            registry.Requests[1].Select(q => (q.Kind, q.Name)).Order().ToArray());
    }

    // ── this machine ──────────────────────────────────────────────────────────────

    private ClusterChoice Choice() => new(
        _clusters, _store, Catalog, new Tokens(), _answers, _skillLedger, _agentLedger, _projects, new FakeFacts(), new FakeMachine());

    private static HarnessCatalog Catalog => new([new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand())]);

    private static RegistryCapabilities Capabilities => new(new MetaOnlyRegistry());

    private SkillPushService SkillPush() => new(
        new SkillService(Catalog), new Tokens(), _skills, Capabilities, _skillLedger, new FakeFacts(), new FakeMachine(), _projects, new CheckoutBranches(), new FakeMachineRegistration(), _answers);

    private AgentPushService AgentPush() => new(Catalog, new Tokens(), _agents, Capabilities, _agentLedger, new FakeFacts(), new FakeMachine(), _projects, new CheckoutBranches(), new FakeMachineRegistration(), _answers);

    private async Task<SyncResult> Sync(string? name = null, string? project = null, bool all = false, Func<PullPlan, PullAnswer>? ask = null)
    {
        var steps = new SyncSteps(
            SkillPush(), new SkillPullService(Catalog, new Tokens(), _skills, Capabilities, _skillLedger, new FakeFacts(), _projects, new FakeMachine(), new CheckoutBranches(), _answers),
            AgentPush(), new AgentPullService(Catalog, new Tokens(), _agents, Capabilities, _agentLedger, new FakeFacts(), _projects, new FakeMachine(), new CheckoutBranches(), _answers),
            new NoMemory(), _configurations, new Tokens(), _answers);
        return await new SyncService(_signIn, steps, Catalog, Choice()).RunAsync(
            new SyncScope(RegistryUrl, Home, project) { Pick = new ClusterPick(name, all) }, _ => { }, CancellationToken.None, confirmConfiguration: ask);
    }

    private Task<AgentPushRunResult> HookAgents(string? project = null) => AgentPush().PushAsync(
        new AgentPushRequest([], null, Home, project, RegistryUrl, FromHook: true) { Cluster = Choice().ForHook(RegistryUrl) }, CancellationToken.None);

    private Task<SkillPushRunResult> HookSkill(string name) => SkillPush().PushAsync(
        new SkillPushRequest([name], null, Home, null, RegistryUrl, FromHook: true) { Cluster = Choice().ForHook(RegistryUrl) }, CancellationToken.None);

    private static string Summary(SyncResult result) => Markup.Remove(string.Join('\n', SyncPresenter.Summary(result)));

    private string[] Files() =>
        [.. Directory.GetFiles(Home, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Home, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private string Agent(string name) => Path.Combine(Home, "agents", name + ".md");

    private void WriteAgent(string name, string body) => Write(Agent(name), FakeAgentApi.File(name, body));

    private void WriteProjectAgent(string name) => Write(Path.Combine(Repo, ".claude", "agents", name + ".md"), FakeAgentApi.File(name, "x"));

    private void WriteSkill(string name, string body) => Write(Path.Combine(Home, "skills", name, "SKILL.md"), Manifest(name, body));

    private static string Manifest(string name, string body) => $"---\nname: {name}\ndescription: d\n---\n{body}\n";

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void PublishSkill(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(Manifest(name, "v1"));
        var file = new RegistrySkillFile("SKILL.md", Convert.ToHexString(SHA256.HashData(bytes)), bytes);
        var hash = SkillFileReader.RegistryHash([new SkillUploadFile(file.RelativePath, file.Content)]);
        _skills.Skills.Add(new RegistrySkill(name, "d", 1, hash, DateTimeOffset.UtcNow));
        _skills.Contents[name] = new RegistrySkillContent(name, 1, hash, [file]);
    }

    // ── fakes ─────────────────────────────────────────────────────────────────────

    private sealed class Clusters : IClusterService
    {
        public List<RemoteCluster> All { get; } = [];

        public int Asked { get; set; }

        public bool TooOld { get; set; }

        public void Add(string name, string[]? skills = null, string[]? agents = null, string? configuration = null) => All.Add(new RemoteCluster
        {
            Id = Guid.NewGuid(), Name = name, Skills = Members(skills), Agents = Members(agents),
            Configurations = Members(configuration is null ? [] : [configuration]),
        });

        private static RemoteClusterMember[] Members(string[]? names) => [.. (names ?? []).Select(n => new RemoteClusterMember(Guid.NewGuid(), n))];

        public Task<ClusterRun<IReadOnlyList<RemoteCluster>>> ListAsync(string? registry, CancellationToken cancellationToken)
        {
            Asked++;
            return Task.FromResult(new ClusterRun<IReadOnlyList<RemoteCluster>>([.. All], true, SessionSyncFailure.None, null, Registry, null));
        }

        public Task<ClusterRun<RemoteCluster>> ShowAsync(string? registry, string name, CancellationToken cancellationToken) => Task.FromResult(
            TooOld ? new ClusterRun<RemoteCluster>(null, false, SessionSyncFailure.Incompatible, "too old", Registry, null)
            : All.FirstOrDefault(c => c.Name == name) is { } cluster
                ? new ClusterRun<RemoteCluster>(cluster, true, SessionSyncFailure.None, null, Registry, null)
                : new ClusterRun<RemoteCluster>(null, false, SessionSyncFailure.None, null, Registry, new ClusterRefusal(ClusterRefusal.UnknownCluster, "no such cluster")));

        /// <summary>Whether the registry lists <c>cluster-coverage</c>; without it no coverage is asked, as the real service does.</summary>
        public bool Covers { get; set; }

        public int CoverageAsked { get; private set; }

        /// <summary>The skills and agents of projects, which the coverage of a cluster with that project lists.</summary>
        public List<(ClusterItemKind Kind, string Name, Guid ProjectId)> ProjectItems { get; } = [];

        /// <summary>Changes the coverage the registry answers, to tell its answer from the remembered record.</summary>
        public Func<ClusterCoverage, ClusterCoverage>? Change { get; set; }

        // As the registry (registry#133): personal members, every item of a member project, the projects and the configuration.
        public Task<ClusterRun<ClusterCoverage>> CoverageAsync(string? registry, string name, CancellationToken cancellationToken)
        {
            if (!Covers)
                return Task.FromResult(new ClusterRun<ClusterCoverage>(null, true, SessionSyncFailure.None, null, Registry, null));
            CoverageAsked++;
            var cluster = All.Single(c => c.Name == name);
            var projects = cluster.Projects.Select(p => p.Id).ToHashSet();
            IEnumerable<ClusterCoveredItem> Of(ClusterItemKind kind, IReadOnlyList<RemoteClusterMember> members) =>
            [
                .. members.Select(m => new ClusterCoveredItem(m.Id, m.Name, null, "member")),
                .. ProjectItems.Where(i => i.Kind == kind && projects.Contains(i.ProjectId)).Select(i => new ClusterCoveredItem(Guid.NewGuid(), i.Name, i.ProjectId, "project")),
            ];
            var coverage = new ClusterCoverage
            {
                Id = cluster.Id, Name = cluster.Name, Skills = [.. Of(ClusterItemKind.Skill, cluster.Skills)], Agents = [.. Of(ClusterItemKind.Agent, cluster.Agents)],
                Projects = cluster.Projects, Configuration = cluster.Configurations.FirstOrDefault(),
            };
            return Task.FromResult(new ClusterRun<ClusterCoverage>(Change?.Invoke(coverage) ?? coverage, true, SessionSyncFailure.None, null, Registry, null));
        }

        public Task<ClusterRun<RemoteCluster>> CreateAsync(string? registry, string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ClusterRun<RemoteCluster>> RenameAsync(string? registry, string name, string newName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ClusterRun<bool>> DeleteAsync(string? registry, string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ClusterRun<ClusterChange>> AddAsync(string? registry, string name, IReadOnlyList<string> items, string directory, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ClusterRun<ClusterChange>> RemoveAsync(string? registry, string name, IReadOnlyList<string> items, string directory, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Store : IClusterStore
    {
        public StoredCluster Stored { get; set; } = new(null);

        /// <summary>Whether writing fails.</summary>
        public bool Broken { get; set; }

        public StoredCluster Load(Uri registry) => Stored;

        public bool Save(Uri registry, ChosenCluster cluster)
        {
            if (!Broken)
                Stored = new StoredCluster(cluster);
            return !Broken;
        }

        public bool Forget(Uri registry)
        {
            if (!Broken)
                Stored = new StoredCluster(null);
            return !Broken;
        }
    }

    private sealed class SignedIn : ISignInService
    {
        public AccessTokenInfo? Token { get; set; }

        public Task<SessionCheck> CheckAsync(Uri registry, CancellationToken cancellationToken) =>
            Task.FromResult(new SessionCheck(registry, null, SessionVerification.Verified, "dev") { Token = Token });

        public Task<SignInResult> SignInWithTokenAsync(Uri registry, string value, CancellationToken cancellationToken) => throw new NotSupportedException();


        public Task<SignInResult> SignInAsync(Uri registry, SignInOptions options, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Tokens : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(SessionLookups.Of(
            new StoredToken { Registry = RegistryUrl, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) }));
    }

    private sealed class NoMemory : IMemorySyncService
    {
        public Task<MemoryPushResult> PushAsync(MemoryPushRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new MemoryPushResult(SessionSyncFailure.None, null, Registry, null, [], []));

        public Task<MemoryPullResult> PullAsync(MemoryPullRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new MemoryPullResult(SessionSyncFailure.None, null, Registry, 0, [], []));

        public MemoryStatusResult Status(string? registry, string? harnessHome) => throw new NotSupportedException();

        public Task<MemoryListResult> ListAsync(MemoryListRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MemoryChangeStart> StartChangeAsync(MemoryChangeRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MemoryChangeResult> FinishChangeAsync(MemoryDraft draft, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MemoryDeleteStart> FindDeleteAsync(MemoryDeleteRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MemoryDeleteResult> DeleteAsync(MemoryDeleteTarget target, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MemoryMoveResult> MoveAsync(MemoryMoveRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

/// <summary>The file behind the remembered cluster, redirected to a temp config dir.</summary>
[Collection("ProtostarConfigDir")]
public sealed class ClusterStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pstar-cluster-store-").FullName;
    private readonly string? _previous = Environment.GetEnvironmentVariable("PROTOSTAR_CONFIG_DIR");
    private static readonly Uri A = new("https://a.test");

    public ClusterStoreTests() => Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", _dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", _previous);
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Each_registry_has_its_own_cluster_and_forgetting_one_keeps_the_other()
    {
        var chosen = new ChosenCluster(Guid.NewGuid(), "laptop", DateTimeOffset.UtcNow, [new ChosenMember(ClusterItemKind.Agent, Guid.NewGuid(), "bot")], ["/a"], []);
        var b = new Uri("https://b.test");
        new ClusterStore().Save(A, chosen);
        new ClusterStore().Save(b, chosen with { Name = "server" });

        new ClusterStore().Forget(b);

        var read = new ClusterStore().Load(A).Cluster!;
        Assert.Equal((chosen.Id, "laptop", chosen.Members[0], "/a"), (read.Id, read.Name, read.Members[0], read.LeftAlone[0]));
        Assert.Equal(new StoredCluster(null), new ClusterStore().Load(b));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("null")]
    public void A_damaged_record_is_unreadable_not_missing(string text)
    {
        new ClusterStore().Save(A, new ChosenCluster(Guid.NewGuid(), "laptop", default, [], [], []));
        File.WriteAllText(Directory.GetFiles(Path.Combine(_dir, "clusters")).Single(), text);

        Assert.False(new ClusterStore().Load(A).Readable);
    }
}
