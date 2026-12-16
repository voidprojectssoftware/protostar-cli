using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Xunit;
using static Protostar.Cli.Unit.SkillPushServiceTests;

namespace Protostar.Cli.Unit;

/// <summary>
/// Contract tests for <see cref="IAgentChangeService"/>: two machines (A and B), each a temp Claude Code home with its own
/// ledger, sharing one in-memory registry. A renames or deletes; B pulls and pushes afterwards.
/// </summary>
public sealed class AgentChangeTests : IDisposable
{
    private const string RegistryUrl = "https://registry.test";
    private static readonly Uri Registry = new(RegistryUrl);
    private readonly string _root = Path.GetFullPath(Directory.CreateTempSubdirectory("pstar-agent-change-").FullName);
    private readonly FakeAgentApi _api = new();
    private readonly MetaOnlyRegistry _meta = new();
    private readonly FakeProjects _projects = new() { ByFolder = true };
    private readonly Machine _a;
    private readonly Machine _b;

    public AgentChangeTests()
    {
        _a = new Machine(Path.Combine(_root, "a", ".claude"));
        _b = new Machine(Path.Combine(_root, "b", ".claude"));
        Directory.CreateDirectory(_a.Home);
        Directory.CreateDirectory(_b.Home);
    }

    public void Dispose()
    {
        // git writes its objects read-only, which Windows will not delete.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private string Repo => Path.Combine(_root, "repo");

    private Guid RepoProject => FakeRegistryApi.ProjectIdOf(ProjectFacts.NotGit(Repo, Repo));

    private static readonly StoredToken Token = new() { Registry = RegistryUrl, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) };

    private static HarnessCatalog Catalog => new([new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand())]);

    private AgentChangeService Changes(Machine m) => new(new Tokens(), _api, new RegistryCapabilities(_meta), m.Ledger, new FakeFacts(), _projects, new FakeMachine(), NoSyncState.Instance);

    private Task<AgentPullRunResult> Pull(Machine m) =>
        new AgentPullService(Catalog, new Tokens(), _api, new RegistryCapabilities(_meta), m.Ledger, new FakeFacts(), _projects, new FakeMachine(), new CheckoutBranches(), NoSyncState.Instance)
            .PullAsync(new AgentPullRequest([], null, m.Home, RegistryUrl), CancellationToken.None);

    private Task<AgentPushRunResult> Push(Machine m, bool fromHook = false) =>
        new AgentPushService(Catalog, new Tokens(), _api, new RegistryCapabilities(_meta), m.Ledger, new FakeFacts(), new FakeMachine(), _projects, new CheckoutBranches(), new FakeMachineRegistration(), NoSyncState.Instance)
            .PushAsync(new AgentPushRequest([], null, m.Home, null, RegistryUrl, FromHook: fromHook), CancellationToken.None);

    private async Task<AgentTarget> Find(Machine m, string name, string? projectStart = null, bool projectOnly = false)
    {
        var found = await Changes(m).FindAsync(new AgentTargetRequest(name, RegistryUrl, projectStart, projectOnly), CancellationToken.None);
        Assert.Equal(AgentPullRunFailure.None, found.Failure);
        return found.Target!;
    }

    private async Task<IReadOnlyList<RegistryAgent>> Listed() => (await _api.ListAgentsAsync(Registry, "tok", CancellationToken.None)).Agents!;

    // Both machines have the personal agent `name` from one push on A and one pull on B.
    private async Task<(string OnA, string OnB)> OnBothMachines(string name)
    {
        var onA = Write(Path.Combine(_a.Agents, $"{name}.md"), FakeAgentApi.File(name, "v1"));
        await Push(_a);
        await Pull(_b);
        return (onA, Path.Combine(_b.Agents, $"{name}.md"));
    }

    private static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task A_rename_rewrites_the_name_line_here_and_moves_the_file_and_an_unedited_copy_elsewhere_follows_on_pull()
    {
        var (onA, onB) = await OnBothMachines("reviewer");
        var movedTo = Path.Combine(_a.Agents, "code-reviewer.md");

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "code-reviewer", CancellationToken.None);

        Assert.Equal("code-reviewer", result.NewName);
        Assert.Equal(new LocalAgentRename(onA, true, null, MovedTo: movedTo), Assert.Single(result.Copies));
        Assert.False(File.Exists(onA));
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(movedTo));
        Assert.Null(_a.Ledger.Get(Registry, onA));
        Assert.Equal(("code-reviewer", 1), (_a.Ledger.Get(Registry, movedTo)!.Name, _a.Ledger.Get(Registry, movedTo)!.Version));
        Assert.Equal("code-reviewer", Assert.Single(await Listed()).Name);

        // A: nothing to push and nothing to pull, by hand or from the hook.
        Assert.Empty(new AgentPushService(Catalog, new Tokens(), _api, new RegistryCapabilities(_meta), _a.Ledger, new FakeFacts(), new FakeMachine(), _projects, new CheckoutBranches(), new FakeMachineRegistration(), NoSyncState.Instance).Changed(_a.Home, null, RegistryUrl));
        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single((await Push(_a)).Entries).Outcome.Status);
        Assert.Equal(AgentPullStatus.UpToDate, Assert.Single((await Pull(_a)).Entries).Status);

        // B: the hook sees an unchanged copy and sends nothing; a push by hand reports the rename; the pull follows it in place.
        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single((await Push(_b, fromHook: true)).Entries).Outcome.Status);
        Assert.Equal(AgentPushStatus.Removed, Assert.Single((await Push(_b)).Entries).Outcome.Status);
        var pulled = await Pull(_b);
        Assert.Equal(AgentPullStatus.FollowedRename, Assert.Single(pulled.Entries, e => e.Name == "reviewer").Status);
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(onB));
        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single((await Push(_b)).Entries).Outcome.Status);

        Assert.Single(_api.Pushed); // only A's first backup
        Assert.Equal(["code-reviewer"], (await Listed()).Select(a => a.Name));
    }

    [Fact]
    public async Task An_edited_copy_elsewhere_is_kept_and_reported_and_its_push_does_not_bring_the_old_name_back()
    {
        var (_, onB) = await OnBothMachines("reviewer");
        Write(onB, FakeAgentApi.File("reviewer", "edited on B"));

        await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "code-reviewer", CancellationToken.None);
        var pulled = await Pull(_b);
        var hook = await Push(_b, fromHook: true);
        var byHand = await Push(_b);

        var kept = Assert.Single(pulled.Entries, e => e.Name == "reviewer");
        Assert.Equal(AgentPullStatus.RemovedInRegistry, kept.Status);
        Assert.Contains("edited on B", File.ReadAllText(onB));
        Assert.Equal(AgentPushStatus.Removed, Assert.Single(hook.Entries).Outcome.Status);
        Assert.Equal(AgentPushStatus.Removed, Assert.Single(byHand.Entries).Outcome.Status);
        Assert.Equal(["code-reviewer"], (await Listed()).Select(a => a.Name));
    }

    [Fact]
    public async Task A_rename_is_refused_before_the_registry_is_asked_when_a_copy_here_has_unpushed_changes()
    {
        var (onA, _) = await OnBothMachines("reviewer");
        Write(onA, FakeAgentApi.File("reviewer", "edited on A"));

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "code-reviewer", CancellationToken.None);

        Assert.Null(result.NewName);
        Assert.Equal(onA, Assert.Single(result.Edited).Path);
        Assert.Empty(_api.Changes);
        Assert.Equal(FakeAgentApi.File("reviewer", "edited on A"), File.ReadAllText(onA));
        Assert.Equal("reviewer", Assert.Single(await Listed()).Name);
    }

    [Fact]
    public async Task A_rename_carries_out_a_name_line_edit_here_and_other_machines_follow_it_without_a_conflict()
    {
        var (onA, onB) = await OnBothMachines("reviewer");
        Write(onA, FakeAgentApi.File("senior-reviewer", "v1"));
        Assert.Equal(AgentPushStatus.Refused, Assert.Single((await Push(_a, fromHook: true)).Entries).Outcome.Status);

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "senior-reviewer", CancellationToken.None);
        var movedTo = Path.Combine(_a.Agents, "senior-reviewer.md");

        Assert.Equal("senior-reviewer", result.NewName);
        Assert.Equal(new LocalAgentRename(onA, true, null, AlreadyNamed: true, MovedTo: movedTo), Assert.Single(result.Copies));
        Assert.Equal(new AgentLedgerEntry(AgentPushService.Hash(File.ReadAllBytes(movedTo)), 1, "senior-reviewer", null), _a.Ledger.Get(Registry, movedTo));
        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single((await Push(_a)).Entries).Outcome.Status);
        Assert.Equal(AgentPullStatus.UpToDate, Assert.Single((await Pull(_a)).Entries).Status);

        var pulled = await Pull(_b);
        Assert.Equal(AgentPullStatus.FollowedRename, Assert.Single(pulled.Entries, e => e.Name == "reviewer").Status);
        Assert.DoesNotContain(pulled.Entries, e => e.Status == AgentPullStatus.Conflict);
        Assert.Equal(FakeAgentApi.File("senior-reviewer", "v1"), File.ReadAllText(onB));
        Assert.Single(_api.Pushed);
    }

    [Fact]
    public async Task A_name_line_edit_with_other_edits_is_renamed_and_its_edits_stay_to_push_on_the_same_base()
    {
        var (onA, onB) = await OnBothMachines("reviewer");
        Write(onA, FakeAgentApi.File("senior-reviewer", "v1 and more"));

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "senior-reviewer", CancellationToken.None);
        _api.Bases.Clear();
        var pushed = Assert.Single((await Push(_a)).Entries).Outcome;

        Assert.Equal(new LocalAgentRename(onA, true, null, AlreadyNamed: true, Edited: true, MovedTo: Path.Combine(_a.Agents, "senior-reviewer.md")), Assert.Single(result.Copies));
        Assert.Equal((AgentPushStatus.Created, 2), (pushed.Status, pushed.Version));
        Assert.Equal([1], _api.Bases);
        await Pull(_b);
        await Pull(_b);
        Assert.Equal(FakeAgentApi.File("senior-reviewer", "v1 and more"), File.ReadAllText(onB));
    }

    [Fact]
    public async Task A_copy_edited_under_its_old_name_still_stops_a_rename_even_when_another_copy_carries_the_new_name()
    {
        var (onA, _) = await OnBothMachines("reviewer");
        var second = Write(Path.Combine(_a.Agents, "elsewhere", "reviewer.md"), FakeAgentApi.File("reviewer", "v1"));
        _a.Ledger.Record(Registry, second, _a.Ledger.Get(Registry, onA)!);
        Write(onA, FakeAgentApi.File("senior-reviewer", "v1"));
        Write(second, FakeAgentApi.File("reviewer", "edited"));

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "senior-reviewer", CancellationToken.None);

        Assert.Null(result.NewName);
        Assert.Equal(second, Assert.Single(result.Edited).Path);
        Assert.Empty(_api.Changes);
    }

    [Fact]
    public async Task Remote_and_pull_name_agents_rename_for_a_copy_renamed_here_and_list_the_file_once()
    {
        var (onA, _) = await OnBothMachines("reviewer");
        Write(onA, FakeAgentApi.File("senior-reviewer", "v1"));

        var remote = await new AgentPullService(Catalog, new Tokens(), _api, new RegistryCapabilities(_meta), _a.Ledger, new FakeFacts(), _projects, new FakeMachine(), new CheckoutBranches(), NoSyncState.Instance)
            .CompareAsync(new AgentRemoteRequest(null, _a.Home, RegistryUrl), CancellationToken.None);

        var listed = Assert.Single(remote.Agents);
        Assert.Equal(("reviewer", AgentSyncState.Conflict), (listed.Name, listed.State));
        Assert.Equal(
            "The copy here was renamed to 'senior-reviewer' by editing its `name:` line. Run `protostar agents rename reviewer senior-reviewer` " +
            "to rename the agent in the registry to match, keeping its history.", listed.Note);
    }

    [Fact]
    public async Task A_rename_to_a_taken_name_changes_nothing_here()
    {
        var (onA, _) = await OnBothMachines("reviewer");
        await OnBothMachines("planner");

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "planner", CancellationToken.None);

        Assert.Contains("already have an agent named 'planner'", result.Error);
        Assert.Empty(result.Copies);
        Assert.Equal(FakeAgentApi.File("reviewer", "v1"), File.ReadAllText(onA));
        Assert.Equal("reviewer", _a.Ledger.Get(Registry, onA)!.Name);
    }

    [Fact]
    public async Task A_rename_leaves_a_file_where_it_is_when_the_new_path_is_taken_and_says_why()
    {
        var (onA, _) = await OnBothMachines("reviewer");
        var taken = Write(Path.Combine(_a.Agents, "code-reviewer.md"), "someone else's file");

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "code-reviewer", CancellationToken.None);

        var copy = Assert.Single(result.Copies);
        Assert.Equal((true, null, "code-reviewer.md is already beside it"), (copy.Renamed, copy.MovedTo, copy.StayedBecause));
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(onA));
        Assert.Equal("someone else's file", File.ReadAllText(taken));
        Assert.Equal("code-reviewer", _a.Ledger.Get(Registry, onA)!.Name);
    }

    [Fact]
    public async Task A_rename_leaves_a_file_git_tracks_where_it_is_and_points_at_git_mv()
    {
        var (onA, _) = await OnBothMachines("reviewer");
        Git(_a.Agents, "init", "-q");
        Git(_a.Agents, "add", "reviewer.md");

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "code-reviewer", CancellationToken.None);

        var copy = Assert.Single(result.Copies);
        Assert.Equal((true, (string?)null), (copy.Renamed, copy.MovedTo));
        Assert.Contains("git mv", copy.StayedBecause);
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(onA));
    }

    private static void Git(string directory, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)} failed: {error}");
    }

    [Fact]
    public async Task A_rename_leaves_a_file_named_otherwise_where_it_is_without_a_word()
    {
        var onA = Write(Path.Combine(_a.Agents, "mine.md"), FakeAgentApi.File("reviewer", "v1"));
        await Push(_a);

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "code-reviewer", CancellationToken.None);

        Assert.Equal(new LocalAgentRename(onA, true, null), Assert.Single(result.Copies));
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(onA));
    }

    [Fact]
    public async Task Removing_copies_after_a_delete_deletes_the_files_and_forgets_their_records()
    {
        var (onA, _) = await OnBothMachines("reviewer");
        var target = await Find(_a, "reviewer");
        await Changes(_a).DeleteAsync(target, CancellationToken.None);

        var removed = Changes(_a).RemoveCopies(Registry, target.Copies);

        Assert.Equal([(onA, (string?)null)], removed);
        Assert.False(File.Exists(onA));
        Assert.Null(_a.Ledger.Get(Registry, onA));
    }

    [Fact]
    public async Task A_delete_touches_no_local_file_and_no_machine_pushes_the_agent_back()
    {
        var (onA, onB) = await OnBothMachines("migrator");
        Write(onB, FakeAgentApi.File("migrator", "edited on B"));
        var target = await Find(_a, "migrator");

        var result = await Changes(_a).DeleteAsync(target, CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal(onA, Assert.Single(target.Copies).Path);
        Assert.Empty(await Listed());
        Assert.Equal(FakeAgentApi.File("migrator", "v1"), File.ReadAllText(onA));
        Assert.NotNull(_a.Ledger.Get(Registry, onA)); // kept, so the hook still sees an unchanged copy as backed up

        Assert.Empty(new AgentPushService(Catalog, new Tokens(), _api, new RegistryCapabilities(_meta), _a.Ledger, new FakeFacts(), new FakeMachine(), _projects, new CheckoutBranches(), new FakeMachineRegistration(), NoSyncState.Instance).Changed(_a.Home, null, RegistryUrl));
        Assert.Equal(AgentPushStatus.Removed, Assert.Single((await Push(_a)).Entries).Outcome.Status);
        Assert.Equal(AgentPushStatus.Removed, Assert.Single((await Push(_b, fromHook: true)).Entries).Outcome.Status);
        Assert.Equal(AgentPushStatus.Removed, Assert.Single((await Push(_b)).Entries).Outcome.Status);
        Assert.Equal(AgentPullStatus.RemovedInRegistry, Assert.Single((await Pull(_b)).Entries).Status);
        Assert.Equal(FakeAgentApi.File("migrator", "edited on B"), File.ReadAllText(onB));
        Assert.Empty(await Listed());
    }

    // A project agent in Repo recorded as synced at v1 under a project a link has since moved it out of, found with a
    // registry that lists sync-state answering every copy with answer.
    private async Task<(AgentTarget Target, string Path, FakeSyncStateApi SyncState)> FindMovedAsync(Guid old, Func<SyncStateQuestion, SyncStateAnswer> answer)
    {
        Directory.CreateDirectory(Repo);
        _api.Publish(RepoProject, "reviewer.md", "reviewer", "v1");
        var path = Write(Path.Combine(Repo, ".claude", "agents", "reviewer.md"), FakeAgentApi.File("reviewer", "v1"));
        _a.Ledger.Record(Registry, path, new AgentLedgerEntry(AgentPushService.Hash(File.ReadAllBytes(path)), 1, "reviewer", old));
        _meta.Meta = new RegistryMeta { ApiMajors = [1], Capabilities = [.. MetaOnlyRegistry.Current.Capabilities!, RegistryCapability.SyncState] };
        var syncState = new FakeSyncStateApi { Answer = answer };
        var capabilities = new RegistryCapabilities(_meta);
        var found = await new AgentChangeService(new Tokens(), _api, capabilities, _a.Ledger, new FakeFacts(), _projects, new FakeMachine(),
                new SyncStateAnswers(syncState, capabilities))
            .FindAsync(new AgentTargetRequest("reviewer", RegistryUrl, Repo, ProjectOnly: true), CancellationToken.None);
        Assert.Equal(AgentPullRunFailure.None, found.Failure);
        return (found.Target!, path, syncState);
    }

    [Fact]
    public async Task With_sync_state_the_registry_says_where_a_link_moved_an_agent()
    {
        var old = Guid.NewGuid();
        var (target, path, syncState) = await FindMovedAsync(old, q => new SyncStateAnswer(RegistrySyncState.MovedToProject, false,
            new SyncStateCurrent("reviewer", RepoProject, 1, q.ContentHash, 1), new SyncStateProject(RepoProject, "app")));

        Assert.Equal(path, Assert.Single(target.Copies).Path);
        Assert.Equal(RepoProject, _a.Ledger.Get(Registry, path)!.ProjectId);
        var asked = Assert.Single(Assert.Single(syncState.Requests));
        Assert.Equal(SyncStateQuestion.Of(SyncItemKind.Agent, "reviewer", old, 1, AgentPushService.Hash(File.ReadAllBytes(path))), asked);
        Assert.Empty(_api.Downloads);
    }

    [Fact]
    public async Task With_sync_state_a_copy_the_registry_does_not_place_in_the_agent_s_project_is_not_its_copy()
    {
        // The CLI's own rule would follow this record (the list has no reviewer under the old project, and v1's content is the
        // recorded content); the registry's answer decides instead.
        var old = Guid.NewGuid();
        var (target, path, syncState) = await FindMovedAsync(old, _ => new SyncStateAnswer(RegistrySyncState.NotInRegistry, null));

        Assert.Empty(target.Copies);
        Assert.Equal(old, _a.Ledger.Get(Registry, path)!.ProjectId);
        Assert.Single(syncState.Requests);
    }

    [Fact]
    public async Task A_name_that_is_personal_and_this_projects_is_refused_with_both_and_each_option_picks_one()
    {
        Directory.CreateDirectory(Repo);
        _api.Publish(null, "linter.md", "linter", "personal");
        _api.Publish(RepoProject, "linter.md", "linter", "project");

        var ambiguous = await Changes(_a).FindAsync(new AgentTargetRequest("linter", RegistryUrl, Repo), CancellationToken.None);
        var personal = await Find(_a, "linter");
        var project = await Find(_a, "linter", Repo, projectOnly: true);

        Assert.Equal(AgentPullRunFailure.Ambiguous, ambiguous.Failure);
        Assert.Contains("both a personal agent and an agent of project app", ambiguous.Detail);
        Assert.Contains("--personal-only", ambiguous.Detail);
        Assert.Null(personal.Agent.ProjectId);
        Assert.Equal(RepoProject, project.Agent.ProjectId);
    }

    [Fact]
    public async Task Only_the_project_agent_with_project_and_a_missing_one_says_where_it_is()
    {
        Directory.CreateDirectory(Repo);
        _api.Publish(null, "reviewer.md", "reviewer", "personal");

        var found = await Changes(_a).FindAsync(new AgentTargetRequest("reviewer", RegistryUrl, Repo, ProjectOnly: true), CancellationToken.None);

        Assert.Equal(AgentPullRunFailure.AgentNotFound, found.Failure);
        Assert.Contains("There is a personal agent of that name: pass --personal-only", found.Detail);
    }

    [Fact]
    public async Task A_registry_without_agents_is_named_too_old_before_anything_is_looked_up()
    {
        _meta.Meta = MetaOnlyRegistry.Current with { Capabilities = MetaOnlyRegistry.Current.Capabilities!.Where(c => c != RegistryCapability.Agents).ToArray() };

        var found = await Changes(_a).FindAsync(new AgentTargetRequest("reviewer", RegistryUrl, null), CancellationToken.None);

        Assert.Equal(AgentPullRunFailure.RegistryTooOld, found.Failure);
        Assert.Contains("too old", found.Detail);
        Assert.Equal(0, _api.ListCalls);
    }

    // ----- The registry's name rules (registry#181), each only when /v1/meta lists it -----

    private void Lists(params string[] extra) =>
        _meta.Meta = MetaOnlyRegistry.Current with { Capabilities = [.. MetaOnlyRegistry.Current.Capabilities!, .. extra] };

    [Fact]
    public async Task With_name_lookup_a_name_that_is_personal_and_this_projects_is_refused_with_the_registrys_candidates()
    {
        Lists(RegistryCapability.NameLookup);
        Directory.CreateDirectory(Repo);
        _api.Publish(null, "linter.md", "linter", "personal");
        _api.Publish(RepoProject, "linter.md", "linter", "project");

        var ambiguous = await Changes(_a).FindAsync(new AgentTargetRequest("linter", RegistryUrl, Repo), CancellationToken.None);
        var personal = await Find(_a, "linter");
        var project = await Find(_a, "linter", Repo, projectOnly: true);

        Assert.Equal(AgentPullRunFailure.Ambiguous, ambiguous.Failure);
        Assert.Contains("personal agent: id ", ambiguous.Detail);
        Assert.Contains("agent of project app: id ", ambiguous.Detail);
        Assert.Contains("--id <id>", ambiguous.Detail);
        Assert.Null(personal.Agent.ProjectId);
        Assert.Equal(RepoProject, project.Agent.ProjectId);
        Assert.Equal([("linter", true, (Guid?)RepoProject), ("linter", true, null), ("linter", false, (Guid?)RepoProject)], _api.Lookups);
        Assert.Equal(0, _api.ListCalls);
    }

    [Fact]
    public async Task With_name_lookup_a_missing_project_agent_says_from_the_candidates_that_there_is_a_personal_one()
    {
        Lists(RegistryCapability.NameLookup);
        Directory.CreateDirectory(Repo);
        _api.Publish(null, "reviewer.md", "reviewer", "personal");

        var found = await Changes(_a).FindAsync(new AgentTargetRequest("reviewer", RegistryUrl, Repo, ProjectOnly: true), CancellationToken.None);

        Assert.Equal(AgentPullRunFailure.AgentNotFound, found.Failure);
        Assert.Contains("There is a personal agent of that name: pass --personal-only", found.Detail);
        Assert.Single(_api.Lookups);
    }

    [Fact]
    public async Task Without_name_lookup_the_agents_list_decides_as_before()
    {
        Directory.CreateDirectory(Repo);
        _api.Publish(null, "linter.md", "linter", "personal");
        _api.Publish(RepoProject, "linter.md", "linter", "project");

        var ambiguous = await Changes(_a).FindAsync(new AgentTargetRequest("linter", RegistryUrl, Repo), CancellationToken.None);

        Assert.Contains("both a personal agent and an agent of project app", ambiguous.Detail);
        Assert.Empty(_api.Lookups);
        Assert.Equal(1, _api.ListCalls);
    }

    [Fact]
    public async Task With_rename_rewrites_name_the_stored_file_says_the_new_name_and_the_copy_here_is_up_to_date_with_it()
    {
        Lists(RegistryCapability.RenameRewritesName);
        var (onA, onB) = await OnBothMachines("reviewer");
        var movedTo = Path.Combine(_a.Agents, "code-reviewer.md");

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "code-reviewer", CancellationToken.None);

        Assert.Equal("code-reviewer", result.NewName);
        Assert.Equal([("reviewer", (Guid?)null, "code-reviewer")], _api.RenamedSettingName);
        Assert.Empty(_api.Changes);
        var stored = Assert.Single(await Listed());
        Assert.Equal(("code-reviewer", 2), (stored.Name, stored.Version));
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(movedTo));
        Assert.Equal(("code-reviewer", 2), (_a.Ledger.Get(Registry, movedTo)!.Name, _a.Ledger.Get(Registry, movedTo)!.Version));
        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single((await Push(_a)).Entries).Outcome.Status);
        Assert.Equal(AgentPullStatus.UpToDate, Assert.Single((await Pull(_a)).Entries).Status);

        // B follows the rename and ends with the stored file, with nothing to push.
        await Pull(_b);
        await Pull(_b);
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(onB));
        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single((await Push(_b)).Entries).Outcome.Status);
        Assert.Single(_api.Pushed);
    }

    [Fact]
    public async Task With_rename_rewrites_name_a_name_line_edit_with_other_edits_pushes_on_the_version_the_rename_stored()
    {
        Lists(RegistryCapability.RenameRewritesName);
        var (onA, _) = await OnBothMachines("reviewer");
        Write(onA, FakeAgentApi.File("senior-reviewer", "v1 and more"));

        await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "senior-reviewer", CancellationToken.None);
        _api.Bases.Clear();
        var pushed = Assert.Single((await Push(_a)).Entries).Outcome;

        Assert.Equal((AgentPushStatus.Created, 3), (pushed.Status, pushed.Version));
        Assert.Equal([2], _api.Bases);
    }

    [Fact]
    public async Task With_rename_rewrites_name_a_push_landing_during_it_changes_nothing_here()
    {
        Lists(RegistryCapability.RenameRewritesName);
        var (onA, _) = await OnBothMachines("reviewer");
        _api.RenameRaces = true;

        var result = await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "code-reviewer", CancellationToken.None);

        Assert.Null(result.NewName);
        Assert.Contains("while it was being renamed, so nothing changed", result.Error);
        Assert.Equal(FakeAgentApi.File("reviewer", "v1"), File.ReadAllText(onA));
        Assert.Equal("reviewer", _a.Ledger.Get(Registry, onA)!.Name);
    }

    [Fact]
    public async Task Without_rename_rewrites_name_the_rename_leaves_the_stored_file_as_it_was()
    {
        await OnBothMachines("reviewer");

        await Changes(_a).RenameAsync(await Find(_a, "reviewer"), "code-reviewer", CancellationToken.None);

        Assert.Empty(_api.RenamedSettingName);
        Assert.Equal([("reviewer", (Guid?)null, (string?)"code-reviewer")], _api.Changes);
        Assert.Equal(1, Assert.Single(await Listed()).Version);
    }

    private sealed record Machine(string Home)
    {
        public AgentPushTests.FakeAgentLedger Ledger { get; } = new();

        public string Agents => Path.Combine(Home, "agents");
    }

    private sealed class Tokens : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(SessionLookups.Of(Token));
    }
}
