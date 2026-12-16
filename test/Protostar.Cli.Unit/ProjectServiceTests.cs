using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Xunit;
using static Protostar.Cli.Unit.SkillPushServiceTests;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="IProjectService"/>: <c>protostar projects</c> show, link and unlink.</summary>
public sealed class ProjectServiceTests : IDisposable
{
    private const string Registry = "https://registry.test";
    private static readonly Guid MachineId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private readonly string _folder = Path.GetFullPath(Directory.CreateTempSubdirectory("pstar-project-").FullName);
    private readonly FakeApi _api = new();
    private readonly RecordingResolver _resolver = new();
    private readonly FakeLedger _ledger = new();
    private readonly AgentPushTests.FakeAgentLedger _agentLedger = new();
    // Overrides _token when set, for a lookup a stored token alone cannot give (an unreachable refresh).
    private SessionLookup? _session;
    private StoredToken? _token = new() { Registry = Registry, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) };

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private readonly MetaOnlyRegistry _meta = new();

    private readonly List<DiscoveredSkill> _local = [];
    private FakeRegistryApi _skills = new();

    private ProjectService Sut() => new(
        _resolver, new FakeTokens(() => _session ?? SessionLookups.Of(_token)), new RegistryCapabilities(_meta), _api, new FakeMachine(), _ledger, _agentLedger,
        new FakeSkillService(_local), _skills, new HarnessCatalog([new AgentHarness(_localAgents)]), _agentApi, _answers);

    // A registry without sync-state unless a test says otherwise: never asked, so the CLI's own rule settles what is left behind.
    private readonly FakeSyncStateApi _syncState = new();
    private ISyncStateAnswers _answers;

    public ProjectServiceTests() => _answers = new SyncStateAnswers(_syncState, MetaOnlyRegistry.Capabilities(MetaOnlyRegistry.Current));

    private readonly List<DiscoveredAgent> _localAgents = [];
    private readonly FakeAgentApi _agentApi = new();

    // A project agent in the folder whose record says it synced at v1 as an agent of project synced; edited when changedHere.
    private void AgentCopy(string name, Guid synced, bool changedHere = false)
    {
        var path = Path.Combine(_folder, ".claude", "agents", name + ".md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, FakeAgentApi.File(name, "body"));
        _agentLedger.Record(new Uri(Registry), path, new AgentLedgerEntry(AgentPushService.Hash(File.ReadAllBytes(path)), 1, name, synced));
        if (changedHere)
            File.AppendAllText(path, "changed here\n");
        _localAgents.Add(new DiscoveredAgent { Name = name, Description = "A test agent.", Scope = AgentScope.Project, Path = path, RelativePath = name + ".md", ProjectRoot = _folder });
    }

    // A project skill in the folder whose record says it synced at v1 as a skill of project synced; edited when changedHere.
    private DiscoveredSkill Copy(string name, Guid synced, bool changedHere = false)
    {
        var path = Path.Combine(_folder, ".claude", "skills", name);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "SKILL.md"), $"---\nname: {name}\ndescription: d\n---\nbody\n");
        var copy = new DiscoveredSkill { Name = name, Scope = SkillScope.Project, Path = path, ProjectRoot = _folder };
        _ledger.Record(new Uri(Registry), path, new SkillLedgerEntry(SkillFileReader.Hash(SkillFileReader.Read(path)), 1, name, synced));
        if (changedHere)
            File.AppendAllText(Path.Combine(path, "SKILL.md"), "changed here\n");
        _local.Add(copy);
        return copy;
    }

    [Fact]
    public async Task Show_asks_the_registry_with_the_facts_the_session_resolver_gives()
    {
        var result = await Sut().ShowAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal(ProjectFailure.None, result.Failure);
        Assert.Equal("widget", result.Project!.Name);
        Assert.Equal([_folder], _resolver.Asked);
        Assert.Same(result.Facts, _api.LastFacts);
        Assert.Equal(MachineId, _api.LastMachine);
    }

    [Fact]
    public async Task A_registry_without_projects_is_refused_before_it_is_asked_and_local_facts_still_show()
    {
        _meta.Meta = new RegistryMeta { ApiMajors = [1], Capabilities = ["sessions"] };

        var result = await Sut().ShowAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal(ProjectFailure.Incompatible, result.Failure);
        Assert.Equal("This registry is too old for projects. Update the registry.", result.Detail);
        Assert.NotNull(result.Facts);
        Assert.Equal(0, _api.Calls);
    }

    [Fact]
    public async Task Offline_show_still_returns_what_can_be_worked_out_locally()
    {
        _api.Error = "Could not reach the registry: connection refused";

        var result = await Sut().ShowAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal(ProjectFailure.Failed, result.Failure);
        Assert.Null(result.Project);
        Assert.Equal(_folder, result.Facts.WorkingDirectory);
        Assert.Contains("connection refused", result.Detail);
    }

    [Fact]
    public async Task Signed_out_show_returns_local_facts_without_calling_the_registry()
    {
        _token = null;

        var result = await Sut().ShowAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal(ProjectFailure.NotLoggedIn, result.Failure);
        Assert.Equal(_folder, result.Facts.Directory);
        Assert.Equal(0, _api.Calls);
    }

    [Fact]
    public async Task Show_with_a_session_the_registry_could_not_be_reached_to_refresh_fails_with_local_facts()
    {
        _session = SessionLookups.Unreachable(Registry);

        var result = await Sut().ShowAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal(ProjectFailure.Failed, result.Failure);
        Assert.Equal(_folder, result.Facts.Directory);
        Assert.Equal(0, _api.Calls);
    }

    [Fact]
    public async Task Link_sends_the_folders_facts_and_the_project_named()
    {
        var result = await Sut().LinkAsync(Registry, _folder, "github.com/acme/widget", CancellationToken.None);

        Assert.Equal("linked", result.Change!.Outcome);
        Assert.Equal("github.com/acme/widget", _api.LastTarget);
        Assert.Same(result.Facts, _api.LastFacts);
    }

    [Fact]
    public async Task A_refused_link_reports_why()
    {
        _api.Error = "No project 'nope'.";

        var result = await Sut().LinkAsync(Registry, _folder, "nope", CancellationToken.None);

        Assert.Null(result.Change);
        Assert.Equal(ProjectFailure.Failed, result.Failure);
        Assert.Equal("No project 'nope'.", result.Detail);
    }

    [Fact]
    public async Task Unlink_sends_the_folders_facts()
    {
        var result = await Sut().UnlinkAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal("unlinked", result.Change!.Outcome);
        Assert.Same(result.Facts, _api.LastFacts);
    }

    [Fact]
    public async Task A_link_that_moves_skills_points_this_machines_records_of_them_at_the_new_project()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var registry = new Uri(Registry);
        _api.ProjectBefore = from;
        _api.Linked = new ProjectLinkChange { Outcome = "linked", Project = new RemoteProject { ProjectId = to, Name = "repo" }, MovedSkills = ["notes"] };
        var here = new SkillLedgerEntry("h1", 1, "notes", from);
        var otherCheckout = new SkillLedgerEntry("h2", 2, "notes", from);
        var otherSkill = new SkillLedgerEntry("h3", 1, "deploy", from);
        var otherProject = new SkillLedgerEntry("h4", 1, "notes", Guid.NewGuid());
        var global = new SkillLedgerEntry("h5", 1, "notes");
        _ledger.Record(registry, "/f/.claude/skills/notes", here);
        _ledger.Record(registry, "/g/.claude/skills/notes", otherCheckout);
        _ledger.Record(registry, "/f/.claude/skills/deploy", otherSkill);
        _ledger.Record(registry, "/h/.claude/skills/notes", otherProject);
        _ledger.Record(registry, "/home/.claude/skills/notes", global);

        await Sut().LinkAsync(Registry, _folder, "repo", CancellationToken.None);

        Assert.Equal(here with { ProjectId = to }, _ledger.Get(registry, "/f/.claude/skills/notes"));
        Assert.Equal(otherCheckout with { ProjectId = to }, _ledger.Get(registry, "/g/.claude/skills/notes"));
        Assert.Equal(otherSkill, _ledger.Get(registry, "/f/.claude/skills/deploy"));
        Assert.Equal(otherProject, _ledger.Get(registry, "/h/.claude/skills/notes"));
        Assert.Equal(global, _ledger.Get(registry, "/home/.claude/skills/notes"));
    }

    [Fact]
    public async Task An_unlink_that_moves_skills_back_points_the_records_back()
    {
        var linked = Guid.NewGuid();
        var own = Guid.NewGuid();
        var registry = new Uri(Registry);
        _api.ProjectBefore = linked;
        _api.Unlinked = new ProjectLinkChange { Outcome = "unlinked", Project = new RemoteProject { ProjectId = own, Name = "f" }, MovedSkills = ["notes"] };
        _ledger.Record(registry, "/f/.claude/skills/notes", new SkillLedgerEntry("h1", 3, "notes", linked));

        await Sut().UnlinkAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal(own, _ledger.Get(registry, "/f/.claude/skills/notes")!.ProjectId);
    }

    [Fact]
    public async Task A_refused_link_leaves_the_ledger_alone()
    {
        var from = Guid.NewGuid();
        var registry = new Uri(Registry);
        _api.ProjectBefore = from;
        _ledger.Record(registry, "/f/.claude/skills/notes", new SkillLedgerEntry("h1", 1, "notes", from));
        _api.LinkError = "Nothing changed: 'repo' already has a skill named notes.";

        var result = await Sut().LinkAsync(Registry, _folder, "repo", CancellationToken.None);

        Assert.Null(result.Change);
        Assert.Equal(from, _ledger.Get(registry, "/f/.claude/skills/notes")!.ProjectId);
    }

    // ----- skills an unlink leaves behind (cli#129) -----

    [Fact]
    public async Task An_unlink_lists_the_skills_it_leaves_behind_and_what_becomes_of_each()
    {
        var linked = Guid.NewGuid();
        var own = Guid.NewGuid();
        _api.ProjectBefore = linked;
        _api.Unlinked = new ProjectLinkChange { Outcome = "unlinked", Project = new RemoteProject { ProjectId = own, Name = "notes" } };
        Copy("deploy", linked, changedHere: true);
        Copy("lint", linked);
        Copy("gone", linked);
        Copy("mine", linked);
        _skills.Skills.Add(new RegistrySkill("deploy", null, 1, "", DateTimeOffset.UnixEpoch, linked, "widget"));
        _skills.Skills.Add(new RegistrySkill("lint", null, 1, "", DateTimeOffset.UnixEpoch, linked, "widget"));
        _skills.Skills.Add(new RegistrySkill("mine", null, 1, "", DateTimeOffset.UnixEpoch, linked, "widget"));
        _skills.Skills.Add(new RegistrySkill("Mine", null, 2, "", DateTimeOffset.UnixEpoch, own, "notes"));
        _skills.Removed.Add(new RegistryRemovedSkill("gone", linked, 1, "gone-now"));

        var result = await Sut().UnlinkAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal("widget", result.LeftFrom);
        Assert.Equal(
            [
                new SkillLeftBehind("deploy", LeftSkillFate.ChangedHere), new SkillLeftBehind("gone", LeftSkillFate.Removed),
                new SkillLeftBehind("lint", LeftSkillFate.StillLinked), new SkillLeftBehind("mine", LeftSkillFate.FolderHasOwn),
            ],
            result.LeftSkills);
        Assert.Equal(1, _skills.ListCalls);
        Assert.Empty(_syncState.Requests);
    }

    // ----- the registry settles what is left behind where it lists sync-state (cli#225) -----

    [Fact]
    public async Task A_registry_that_decides_sync_state_settles_left_behind_skills_and_agents_in_one_request_and_no_list()
    {
        var linked = Guid.NewGuid();
        var own = Guid.NewGuid();
        _api.ProjectBefore = linked;
        _api.Unlinked = new ProjectLinkChange { Outcome = "unlinked", Project = new RemoteProject { ProjectId = own, Name = "notes" } };
        Copy("deploy", linked, changedHere: true);
        Copy("lint", linked);
        Copy("mine", linked);
        AgentCopy("gone", linked);
        AgentCopy("helper", linked);
        var fates = new Dictionary<string, LeftBehindFate>
        {
            ["deploy"] = LeftBehindFate.ChangedHere, ["lint"] = LeftBehindFate.StillLinked, ["mine"] = LeftBehindFate.FolderHasOwn,
            ["gone"] = LeftBehindFate.Removed, ["helper"] = LeftBehindFate.GoneFromProject,
        };
        _syncState.Answer = q => new SyncStateAnswer(RegistrySyncState.UpToDate, false, LeftBehind: fates[q.Name]);
        _answers = new SyncStateAnswers(_syncState, FakeSyncStateApi.Capabilities());

        var result = await Sut().UnlinkAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal(
            [
                new SkillLeftBehind("deploy", LeftSkillFate.ChangedHere), new SkillLeftBehind("lint", LeftSkillFate.StillLinked),
                new SkillLeftBehind("mine", LeftSkillFate.FolderHasOwn),
            ],
            result.LeftSkills);
        Assert.Equal([new AgentLeftBehind("gone", LeftAgentFate.Removed), new AgentLeftBehind("helper", LeftAgentFate.GoneFromProject)], result.LeftAgents);
        Assert.Equal("widget", result.LeftFrom);
        Assert.Equal(0, _skills.ListCalls);
        Assert.Equal(0, _agentApi.ListCalls);
        var asked = Assert.Single(_syncState.Requests);
        Assert.Equal(["deploy", "gone", "helper", "lint", "mine"], asked.Select(q => q.Name).Order(StringComparer.Ordinal));
        Assert.All(asked, q => Assert.Equal((linked, own, 1), (q.ProjectId!.Value, q.FolderProjectId!.Value, q.BaseVersion)));
        Assert.Equal(3, asked.Count(q => q.Kind == SyncItemKind.Skill));
        Assert.Equal(2, asked.Count(q => q.Kind == SyncItemKind.Agent));
    }

    [Fact]
    public async Task A_copy_the_registry_says_nothing_left_behind_about_is_settled_by_the_cli_rule()
    {
        var linked = Guid.NewGuid();
        var own = Guid.NewGuid();
        _api.ProjectBefore = linked;
        _api.Unlinked = new ProjectLinkChange { Outcome = "unlinked", Project = new RemoteProject { ProjectId = own, Name = "notes" } };
        Copy("lint", linked);
        _skills.Skills.Add(new RegistrySkill("lint", null, 1, "", DateTimeOffset.UnixEpoch, linked, "widget"));
        _syncState.Answer = _ => new SyncStateAnswer(RegistrySyncState.UpToDate, false);
        _answers = new SyncStateAnswers(_syncState, FakeSyncStateApi.Capabilities());

        var result = await Sut().UnlinkAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal([new SkillLeftBehind("lint", LeftSkillFate.StillLinked)], result.LeftSkills);
        Assert.Single(_syncState.Requests);
        Assert.Equal(1, _skills.ListCalls);
    }

    [Fact]
    public async Task Skills_that_moved_or_synced_in_another_project_are_not_left_behind_and_cost_no_list()
    {
        var linked = Guid.NewGuid();
        var own = Guid.NewGuid();
        _api.ProjectBefore = linked;
        _api.Unlinked = new ProjectLinkChange { Outcome = "unlinked", Project = new RemoteProject { ProjectId = own, Name = "notes" }, MovedSkills = ["pushed"] };
        Copy("pushed", linked);
        Copy("elsewhere", Guid.NewGuid());

        var result = await Sut().UnlinkAsync(Registry, _folder, CancellationToken.None);

        Assert.Null(result.LeftSkills);
        Assert.Equal(0, _skills.ListCalls);
    }

    [Fact]
    public async Task A_list_the_registry_refuses_leaves_each_skill_unknown_but_still_listed()
    {
        var linked = Guid.NewGuid();
        _api.ProjectBefore = linked;
        _api.Unlinked = new ProjectLinkChange { Outcome = "unlinked", Project = new RemoteProject { Name = "notes" } };
        Copy("lint", linked);
        _skills = new FakeRegistryApi { ListError = "boom" };

        var result = await Sut().UnlinkAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal([new SkillLeftBehind("lint", LeftSkillFate.Unknown)], result.LeftSkills);
    }

    [Fact]
    public void Each_fate_says_what_happens_next()
    {
        Assert.StartsWith("unchanged here, so it stays widget's skill and `protostar skills pull` keeps it up to date from there.",
            ProjectPresenter.Fate(new SkillLeftBehind("lint", LeftSkillFate.StillLinked), "widget", "notes"));
        Assert.Equal(
            "changed here since it was pulled, so it now belongs to notes: the next backup (the capture hook, `protostar skills push` or " +
            "`protostar setup`) backs it up there as a new skill.",
            ProjectPresenter.Fate(new SkillLeftBehind("deploy", LeftSkillFate.ChangedHere), "widget", "notes"));
        Assert.Contains("notes has its own 'mine'", ProjectPresenter.Fate(new SkillLeftBehind("mine", LeftSkillFate.FolderHasOwn), "widget", "notes"));
    }

    // ----- agents an unlink leaves behind (cli#133) -----

    [Fact]
    public async Task An_unlink_lists_the_agents_it_leaves_behind_and_what_becomes_of_each()
    {
        var linked = Guid.NewGuid();
        var own = Guid.NewGuid();
        _api.ProjectBefore = linked;
        _api.Unlinked = new ProjectLinkChange { Outcome = "unlinked", Project = new RemoteProject { ProjectId = own, Name = "notes" }, MovedAgents = ["pushed"] };
        AgentCopy("deploy", linked, changedHere: true);
        AgentCopy("lint", linked);
        AgentCopy("gone", linked);
        AgentCopy("mine", linked);
        AgentCopy("pushed", linked);
        AgentCopy("elsewhere", Guid.NewGuid());
        foreach (var name in new[] { "deploy", "lint", "gone", "mine" })
            _agentApi.Publish(linked, name + ".md", name, "body");
        _agentApi.Publish(own, "mine.md", "mine", "the folder's own");
        _agentApi.Delete(linked, "gone");

        var result = await Sut().UnlinkAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal("widget", result.LeftFrom);
        Assert.Null(result.LeftSkills);
        Assert.Equal(
            [
                new AgentLeftBehind("deploy", LeftAgentFate.ChangedHere), new AgentLeftBehind("gone", LeftAgentFate.Removed),
                new AgentLeftBehind("lint", LeftAgentFate.StillLinked), new AgentLeftBehind("mine", LeftAgentFate.FolderHasOwn),
            ],
            result.LeftAgents);
        Assert.Equal(1, _agentApi.ListCalls);
        Assert.Empty(_syncState.Requests);
    }

    [Fact]
    public async Task No_agent_left_behind_costs_no_agent_list()
    {
        _api.ProjectBefore = Guid.NewGuid();
        _api.Unlinked = new ProjectLinkChange { Outcome = "unlinked", Project = new RemoteProject { ProjectId = Guid.NewGuid(), Name = "notes" } };
        AgentCopy("elsewhere", Guid.NewGuid());

        var result = await Sut().UnlinkAsync(Registry, _folder, CancellationToken.None);

        Assert.Null(result.LeftAgents);
        Assert.Null(result.LeftFrom);
        Assert.Equal(0, _agentApi.ListCalls);
    }

    [Fact]
    public void Each_agent_fate_says_what_happens_next()
    {
        Assert.StartsWith("unchanged here, so it stays widget's agent and `protostar agents pull` keeps it up to date from there.",
            ProjectPresenter.Fate(new AgentLeftBehind("lint", LeftAgentFate.StillLinked), "widget", "notes"));
        Assert.Equal(
            "changed here since it was pulled, so it now belongs to notes: the next backup (the capture hook at the end of a session, " +
            "`protostar agents push` or `protostar setup`) backs it up there as a new agent.",
            ProjectPresenter.Fate(new AgentLeftBehind("deploy", LeftAgentFate.ChangedHere), "widget", "notes"));
    }

    // A harness whose only agents are the test's, so no real harness folder is needed.
    [Fact]
    public async Task List_returns_the_projects_sorted_by_short_name()
    {
        _api.Listed.Add(new RemoteProjectListing { Name = "widget-2", Origin = "github.com/fork/widget" });
        _api.Listed.Add(new RemoteProjectListing { Name = "widget", Origin = "github.com/acme/widget" });

        var result = await Sut().ListAsync(Registry, CancellationToken.None);

        Assert.Equal(ProjectFailure.None, result.Failure);
        Assert.Equal(["widget", "widget-2"], result.Projects!.Select(p => p.Name));
        Assert.Equal("github.com/acme/widget", result.Projects![0].Origin);
    }

    [Fact]
    public async Task Rename_sends_the_project_and_the_new_name_as_typed()
    {
        var result = await Sut().RenameAsync(Registry, "widget-2", "Widget-Fork", CancellationToken.None);

        Assert.Equal(ProjectFailure.None, result.Failure);
        Assert.Equal(("widget-2", "Widget-Fork"), _api.LastRename);
        Assert.Equal("widget-fork", result.Rename!.Project.Name);
    }

    [Fact]
    public async Task A_refused_rename_carries_the_registrys_message_naming_the_holder()
    {
        _api.RenameError = "Another of your projects is named 'widget' (00000000-0000-0000-0000-000000000001). Rename that one first, or pick another name.";

        var result = await Sut().RenameAsync(Registry, "widget-2", "widget", CancellationToken.None);

        Assert.Equal(ProjectFailure.Refused, result.Failure);
        Assert.Null(result.Rename);
        Assert.Equal(_api.RenameError, result.Detail);
    }

    [Fact]
    public async Task A_rename_the_registry_could_not_be_reached_for_is_a_failure_not_a_refusal()
    {
        _api.RenameError = "Could not reach the registry: connection refused";

        var result = await Sut().RenameAsync(Registry, "widget-2", "widget", CancellationToken.None);

        Assert.Equal(ProjectFailure.Failed, result.Failure);
    }

    [Fact]
    public async Task A_read_only_token_is_refused_a_rename_before_it_is_sent_but_may_list()
    {
        _session = SessionLookups.ReadOnlyToken(Registry);
        _api.Listed.Add(new RemoteProjectListing { Name = "widget", Origin = "github.com/acme/widget" });

        var renamed = await Sut().RenameAsync(Registry, "widget", "w", CancellationToken.None);
        var listed = await Sut().ListAsync(Registry, CancellationToken.None);

        Assert.Equal(ProjectFailure.ReadOnlyToken, renamed.Failure);
        Assert.Null(_api.LastRename);
        Assert.Equal(ProjectFailure.None, listed.Failure);
    }

    [Fact]
    public async Task A_registry_without_project_names_is_refused_before_a_rename_or_list_is_sent()
    {
        _meta.Meta = new RegistryMeta { ApiMajors = [1], Capabilities = [RegistryCapability.Projects] };

        var renamed = await Sut().RenameAsync(Registry, "widget", "w", CancellationToken.None);
        var listed = await Sut().ListAsync(Registry, CancellationToken.None);

        Assert.Equal(ProjectFailure.Incompatible, renamed.Failure);
        Assert.Equal("This registry is too old for listing and renaming projects. Update the registry.", renamed.Detail);
        Assert.Equal(ProjectFailure.Incompatible, listed.Failure);
        Assert.Equal(0, _api.Calls);
    }

    [Fact]
    public async Task Show_still_works_on_a_registry_without_project_names()
    {
        _meta.Meta = new RegistryMeta { ApiMajors = [1], Capabilities = [RegistryCapability.Projects] };

        var result = await Sut().ShowAsync(Registry, _folder, CancellationToken.None);

        Assert.Equal(ProjectFailure.None, result.Failure);
    }

    private sealed class AgentHarness(List<DiscoveredAgent> agents) : IHarness, IAgentCapability
    {
        public string Id => "fake";
        public string DisplayName => "Fake";

        public bool TryLocate(string? rootOverride, out HarnessLocation location)
        {
            location = new HarnessLocation("/cfg", "/cfg/settings.json");
            return true;
        }

        public IReadOnlyList<DiscoveredAgent> DiscoverAgents(HarnessLocation location, string? projectStart) => agents;

        public string GlobalAgentsDirectory(HarnessLocation location) => "/cfg/agents";

        public string ProjectAgentsDirectory(string projectRoot) => Path.Combine(projectRoot, ".claude", "agents");
    }

    private sealed class RecordingResolver : IProjectFactsResolver
    {
        public List<string> Asked { get; } = [];

        public ProjectFacts Resolve(string workingDirectory)
        {
            Asked.Add(workingDirectory);
            return ProjectFacts.NotGit(workingDirectory, workingDirectory);
        }
    }

    private sealed class FakeApi : IProjectApi
    {
        public string? Error { get; set; }

        /// <summary>When set, only the link or unlink fails, with this message.</summary>
        public string? LinkError { get; set; }

        /// <summary>The project the folder resolves to before a link or unlink.</summary>
        public Guid? ProjectBefore { get; set; }

        public ProjectLinkChange Linked { get; set; } = new() { Outcome = "linked", Project = Widget };
        public ProjectLinkChange Unlinked { get; set; } = new() { Outcome = "unlinked", Project = Widget };
        public int Calls { get; private set; }
        public ProjectFacts? LastFacts { get; private set; }
        public Guid LastMachine { get; private set; }
        public string? LastTarget { get; private set; }

        private static readonly RemoteProject Widget = new() { Name = "widget", RecognisedBy = "folder" };

        public Task<ApiResult<RemoteProject>> ResolveProjectAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
            Task.FromResult(Record(machineId, facts, Widget with { ProjectId = ProjectBefore }));

        public Task<ApiResult<ProjectLinkChange>> LinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, string project, CancellationToken cancellationToken)
        {
            LastTarget = project;
            return Task.FromResult(LinkError is null ? Record(machineId, facts, Linked) : ApiResult<ProjectLinkChange>.Fail(LinkError));
        }

        public Task<ApiResult<ProjectLinkChange>> UnlinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
            Task.FromResult(Record(machineId, facts, Unlinked));

        /// <summary>What <c>GET /v1/projects</c> answers, in the registry's order.</summary>
        public List<RemoteProjectListing> Listed { get; } = [];

        /// <summary>When set, the rename is refused with this message.</summary>
        public string? RenameError { get; set; }

        public (string Project, string Name)? LastRename { get; private set; }

        public Task<ApiResult<IReadOnlyList<RemoteProjectListing>>> ListProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Error is null ? ApiResult<IReadOnlyList<RemoteProjectListing>>.Success(Listed) : ApiResult<IReadOnlyList<RemoteProjectListing>>.Fail(Error));
        }

        public Task<ApiResult<ProjectRename>> RenameProjectAsync(Uri registry, string accessToken, string project, string name, CancellationToken cancellationToken)
        {
            Calls++;
            LastRename = (project, name);
            return Task.FromResult(RenameError is null
                ? ApiResult<ProjectRename>.Success(new ProjectRename { Outcome = "renamed", Project = new RemoteProjectListing { Name = name.ToLowerInvariant(), Origin = "github.com/acme/widget" } })
                : ApiResult<ProjectRename>.Fail(RenameError));
        }

        private ApiResult<T> Record<T>(Guid machineId, ProjectFacts facts, T value)
        {
            Calls++;
            LastMachine = machineId;
            LastFacts = facts;
            return Error is null ? ApiResult<T>.Success(value) : ApiResult<T>.Fail(Error);
        }
    }

    private sealed class FakeMachine : IMachineIdentity
    {
        public MachineInfo Get() => new(MachineId, "test", "linux");

        public bool IsRegisteredWith(Uri registry) => true;

        public void ForgetRegistration(Uri registry) => throw new NotSupportedException();

        public void Rename(string name) => throw new NotSupportedException();

        public void MarkRegistered(Uri registry)
        {
        }
    }

    private sealed class FakeTokens(Func<SessionLookup> session) : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(session());
    }
}
