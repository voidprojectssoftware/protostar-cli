using Protostar.Cli.Agents;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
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
/// What setup's plan says it will write (cli#336), for each folder the run writes into. Setup run inside a checkout pulls that
/// checkout's project skills, agents and memory through the folder it starts in, so the plan lists it too (cli#344).
/// </summary>
public sealed class SetupPlannerTests : IDisposable
{
    private static readonly Uri Registry = new("https://registry.test");
    private static readonly Guid AcmeWeb = Guid.NewGuid();
    private static readonly Guid DataPipeline = Guid.NewGuid();

    private readonly string _root = Directory.CreateTempSubdirectory("pstar-plan-").FullName;
    private readonly Compare _compare = new();
    private readonly Memory _memory = new();

    public SetupPlannerTests()
    {
        Directory.CreateDirectory(Home);
        // What the registry holds: a personal skill and agent, acme-web's project skill and its memory.
        _compare.Skills.Add(Skill("pr-review", null));
        _compare.Skills.Add(Skill("acme-deploy-preview", AcmeWeb, "acme-web"));
        _compare.Skills.Add(Skill("pipeline-lint", DataPipeline, "data-pipeline"));
        _compare.Agents.Add(new AgentComparison(Harness, "reviewer", AgentSyncState.NotInstalled, Agent("reviewer", null), null, null));
        _memory.Projects.Add(new MemoryListedProject(AcmeWeb, "acme-web",
            [new MemoryListedFile("MEMORY.md", 1, null, []), new MemoryListedFile("deploy-notes.md", 1, null, [])]));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Home => Path.Combine(_root, "home", ".claude");

    private static readonly ClaudeCodeHarness Harness = new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());

    [Fact]
    public async Task Setup_run_inside_a_checkout_plans_that_checkouts_project_skill_and_memory()
    {
        var acme = Path.Combine(_root, "repos", "acme-web");
        var scope = new SyncScope(null, Home, acme) { StartCheckout = new FoundCheckout(acme, AcmeWeb, "acme-web") };

        var writes = await Planner().PlanAsync(scope, CancellationToken.None);

        Assert.Contains(new PlannedWrite(PlannedKind.Skill, Harness.GlobalSkillsDirectory(Location), null, 1, 0), writes);
        Assert.Contains(new PlannedWrite(PlannedKind.Agent, Harness.GlobalAgentsDirectory(Location), null, 1, 0), writes);
        Assert.Contains(new PlannedWrite(PlannedKind.Skill, Harness.ProjectSkillsDirectory(acme), "acme-web", 1, 0), writes);
        Assert.Contains(writes, w => w is { Kind: PlannedKind.Memory, Project: "acme-web", New: 2 });
        // data-pipeline has no checkout here, so nothing of it is planned, as nothing of it is written.
        Assert.DoesNotContain(writes, w => w.Project == "data-pipeline");
        Assert.Equal(5, writes.Sum(w => w.New));
    }

    [Fact]
    public async Task Setup_run_outside_any_checkout_plans_only_personal_items()
    {
        var writes = await Planner().PlanAsync(new SyncScope(null, Home, _root), CancellationToken.None);

        Assert.All(writes, w => Assert.Null(w.Project));
        Assert.Equal(2, writes.Sum(w => w.New));
    }

    [Fact]
    public async Task A_checkout_found_with_projects_is_planned_as_the_one_it_starts_in_is()
    {
        var acme = Path.Combine(_root, "repos", "acme-web");
        var scope = new SyncScope(null, Home, _root) { Checkouts = [new FoundCheckout(acme, AcmeWeb, "acme-web")] };

        var writes = await Planner().PlanAsync(scope, CancellationToken.None);

        Assert.Contains(new PlannedWrite(PlannedKind.Skill, Harness.ProjectSkillsDirectory(acme), "acme-web", 1, 0), writes);
        Assert.Contains(writes, w => w is { Kind: PlannedKind.Memory, Project: "acme-web", New: 2 });
    }

    private HarnessLocation Location => Harness.TryLocate(Home, out var location) ? location : throw new InvalidOperationException();

    private SetupPlanner Planner() => new(_compare, _compare, _memory, new HarnessCatalog([Harness]));

    private static RegistrySkill Remote(string name, Guid? project, string? projectName) =>
        new(name, null, 1, "h", DateTimeOffset.UtcNow, project, projectName);

    private static RegistryAgent Agent(string name, Guid? project) =>
        new(name, 1, "h", project, null, 1);

    // A compare from the folder it starts in sees its own project's skills as not installed, and others' as another project's.
    private static (string Name, Guid? Project, string? ProjectName) Skill(string name, Guid? project, string? projectName = null) => (name, project, projectName);

    // The comparisons, as the pull services make them from the folder they are asked about.
    private sealed class Compare : ISkillPullService, IAgentPullService
    {
        public List<(string Name, Guid? Project, string? ProjectName)> Skills { get; } = [];
        public List<AgentComparison> Agents { get; } = [];

        public Task<SkillRemoteResult> CompareAsync(SkillRemoteRequest request, CancellationToken cancellationToken)
        {
            var here = request.ProjectStart is { } start && Path.GetFileName(start) is { } folder ? folder : null;
            return Task.FromResult(new SkillRemoteResult(SkillPullRunFailure.None, null, Registry, [.. Skills.Select(s =>
                new SkillComparison(Harness, s.Name, s.Project is null || s.ProjectName == here ? SkillSyncState.NotInstalled : SkillSyncState.OtherProject,
                    Remote(s.Name, s.Project, s.ProjectName), null, null, Project: s.ProjectName))]));
        }

        public Task<AgentRemoteResult> CompareAsync(AgentRemoteRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRemoteResult(AgentPullRunFailure.None, null, Registry, Agents));

        public Task<SkillPullRunResult> PullAsync(SkillPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SkillPullRunResult> DismissAsync(SkillPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AgentPullRunResult> PullAsync(AgentPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AgentPullRunResult> DismissAsync(AgentPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Memory : IMemorySyncService
    {
        public List<MemoryListedProject> Projects { get; } = [];

        public Task<MemoryListResult> ListAsync(MemoryListRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new MemoryListResult(SessionSyncFailure.None, null, Registry, Projects, []));

        public Task<MemoryPushResult> PushAsync(MemoryPushRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MemoryPullResult> PullAsync(MemoryPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public MemoryStatusResult Status(string? registry, string? harnessHome) => throw new NotSupportedException();
        public Task<MemoryChangeStart> StartChangeAsync(MemoryChangeRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MemoryChangeResult> FinishChangeAsync(MemoryDraft draft, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MemoryDeleteStart> FindDeleteAsync(MemoryDeleteRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MemoryDeleteResult> DeleteAsync(MemoryDeleteTarget target, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MemoryMoveResult> MoveAsync(MemoryMoveRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
