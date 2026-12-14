using System.Security.Cryptography;
using System.Text;
using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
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

    public ClusterSyncTests()
    {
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

    // ── this machine ──────────────────────────────────────────────────────────────

    private ClusterChoice Choice() => new(
        _clusters, _store, Catalog, new Tokens(), _skills, _agents, _skillLedger, _agentLedger, _projects, new FakeFacts(), new FakeMachine());

    private static HarnessCatalog Catalog => new([new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand())]);

    private static RegistryCapabilities Capabilities => new(new MetaOnlyRegistry());

    private SkillPushService SkillPush() => new(
        new SkillService(Catalog), new Tokens(), _skills, Capabilities, _skillLedger, new FakeFacts(), new FakeMachine(), _projects, new CheckoutBranches());

    private AgentPushService AgentPush() => new(Catalog, new Tokens(), _agents, Capabilities, _agentLedger, new FakeFacts(), new FakeMachine(), _projects, new CheckoutBranches());

    private async Task<SyncResult> Sync(string? name = null, string? project = null, bool all = false)
    {
        var steps = new SyncSteps(
            SkillPush(), new SkillPullService(Catalog, new Tokens(), _skills, Capabilities, _skillLedger, new FakeFacts(), _projects, new FakeMachine(), new CheckoutBranches()),
            AgentPush(), new AgentPullService(Catalog, new Tokens(), _agents, Capabilities, _agentLedger, new FakeFacts(), _projects, new FakeMachine(), new CheckoutBranches()),
            new NoMemory());
        return await new SyncService(_signIn, steps, Catalog, Choice()).RunAsync(
            new SyncScope(RegistryUrl, Home, project) { Pick = new ClusterPick(name, all) }, _ => { }, CancellationToken.None);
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

        public void Add(string name, string[]? skills = null, string[]? agents = null) => All.Add(new RemoteCluster
        {
            Id = Guid.NewGuid(), Name = name, Skills = Members(skills), Agents = Members(agents),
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
