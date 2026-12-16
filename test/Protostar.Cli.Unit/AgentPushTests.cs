using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Registry;
using Protostar.Cli.Sync;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Contract tests for <see cref="IAgentPushService"/> over real Claude Code discovery in a temp harness home and an
/// in-memory registry that keeps the registry's versioning rules (base version, stale refusal, tombstones).
/// </summary>
public sealed class AgentPushTests : IDisposable
{
    private const string RegistryUrl = "https://registry.test";
    private static readonly Uri Registry = new(RegistryUrl);
    private readonly string _root = Directory.CreateTempSubdirectory("pstar-agents-").FullName;
    private readonly FakeAgentLedger _ledger = new();
    private readonly FakeAgentApi _api = new();
    private readonly MetaOnlyRegistry _meta = new();
    private readonly SkillPushServiceTests.FakeProjects _projects = new() { ByFolder = true };
    private SessionLookup _session = SessionLookups.Of(new StoredToken { Registry = RegistryUrl, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) });

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Home => Path.Combine(_root, "home", ".claude");

    private string Repo => Path.Combine(_root, "repo");

    private string Personal(string relativePath, string name, string body = "You review code.") =>
        Write(Path.Combine(Home, "agents", relativePath), name, body);

    private string Project(string relativePath, string name, string body = "You lint.") =>
        Write(Path.Combine(Repo, ".claude", "agents", relativePath), name, body);

    private static string Write(string path, string? name, string body)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var nameLine = name is null ? "" : $"name: {name}\n";
        File.WriteAllText(path, $"---\n{nameLine}description: A test agent.\n---\n{body}\n");
        return path;
    }

    private AgentPushService Sut(ISyncStateAnswers? answers = null) => new(
        new HarnessCatalog([new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand())]),
        new FakeTokens(() => _session), _api, new RegistryCapabilities(_meta), _ledger, new SkillPushServiceTests.FakeFacts(), new SkillPushServiceTests.FakeMachine(), _projects, new Protostar.Cli.Projects.CheckoutBranches(), new FakeMachineRegistration(), answers ?? ModelSyncState.Of(_api, _ledger));

    // ----- a sync-state request the registry fails (cli#372) -----

    [Fact]
    public async Task A_sync_state_request_the_registry_fails_stops_the_push_before_anything_is_uploaded_or_recorded()
    {
        var synced = Personal("reviewer.md", "reviewer");
        await Sut().PushAsync(Request(), CancellationToken.None);
        File.AppendAllText(synced, "Edited here.\n");
        Personal("critic.md", "critic");
        var before = _ledger.Get(Registry, synced);
        var pushed = _api.Pushed.Count;
        var answers = ModelSyncState.Of(_api, _ledger);
        answers.Fail = true;

        var result = await Sut(answers).PushAsync(Request(), CancellationToken.None);

        Assert.Equal(AgentPushRunFailure.SyncStateFailed, result.Failure);
        Assert.False(result.Succeeded);
        Assert.Contains("500", result.Detail);
        Assert.Contains("Nothing was changed here or uploaded", AgentPushPresenter.FailureMessage(result, null));
        Assert.Equal(pushed, _api.Pushed.Count);
        Assert.Equal(before, _ledger.Get(Registry, synced));
        Assert.Null(_ledger.Get(Registry, Path.Combine(Home, "agents", "critic.md")));
    }

    [Fact]
    public async Task The_hook_stays_quiet_when_its_sync_state_request_fails_and_uploads_nothing()
    {
        Personal("critic.md", "critic");
        var answers = ModelSyncState.Of(_api, _ledger);
        answers.Fail = true;
        var (log, records) = (new List<string>(), new List<CaptureRecord>());

        var result = await Sut(answers).PushAsync(Request(fromHook: true), CancellationToken.None);
        var exit = CapturePresenter.RenderBackgroundAgentPush(result, TextWriter.Null, log.Add, records.Add);

        Assert.Equal(AgentPushRunFailure.SyncStateFailed, result.Failure);
        Assert.Equal(0, exit);
        Assert.False(Assert.Single(records).Ok);
        Assert.Empty(_api.Pushed);
        Assert.Empty(_ledger.Entries(Registry));
    }

    private AgentPushRequest Request(bool fromHook = false, bool force = false, params string[] names) =>
        new(names, null, Home, Repo, RegistryUrl, force, fromHook);

    [Fact]
    public async Task Backups_says_which_agents_are_backed_up_changed_since_or_never_backed_up()
    {
        // Council wave 4: `agents list --local` did not show an agent edited by hand.
        var kept = Personal("kept.md", "kept");
        var edited = Personal("edited.md", "edited");
        await Sut().PushAsync(Request(), CancellationToken.None);
        File.AppendAllText(edited, "An edit by hand.\n");
        var fresh = Personal("fresh.md", "fresh");
        var catalog = new HarnessCatalog([new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand())]);
        var here = new AgentService(catalog).Discover(null, Home, null).Agents;
        var pushed = _api.Pushed.Count;

        var backups = Sut().Backups(here, RegistryUrl);

        Assert.Equal(new LocalBackup(LocalBackupState.BackedUp, 1), backups[kept]);
        Assert.Equal(new LocalBackup(LocalBackupState.Changed, 1), backups[edited]);
        Assert.Equal(new LocalBackup(LocalBackupState.Never, null), backups[fresh]);
        Assert.Equal(pushed, _api.Pushed.Count);
    }

    [Fact]
    public async Task Personal_and_project_agents_go_up_with_their_scope_and_a_second_run_uploads_nothing()
    {
        Personal("reviewer.md", "reviewer");
        Personal("review/nested.md", "deep-reviewer");
        Project("linter.md", "linter");

        var first = await Sut().PushAsync(Request(), CancellationToken.None);
        var second = await Sut().PushAsync(Request(), CancellationToken.None);

        Assert.Equal(AgentPushRunFailure.None, first.Failure);
        Assert.All(first.Entries, e => Assert.Equal(AgentPushStatus.Created, e.Outcome.Status));
        Assert.Equal(["linter.md", "review/nested.md", "reviewer.md"], _api.Pushed.Select(p => p.Path).Order(StringComparer.Ordinal));
        Assert.Null(_api.Pushed.Single(p => p.Path == "reviewer.md").Project);
        Assert.NotNull(_api.Pushed.Single(p => p.Path == "linter.md").Project);
        Assert.Equal(3, _api.Pushed.Count);
        Assert.All(second.Entries, e => Assert.Equal(AgentPushStatus.Unchanged, e.Outcome.Status));
        // The registry's sync-state answer recognises a copy of a removed agent, so only the second run, with synced agents, lists.
        Assert.Equal(1, _api.ListCalls);
    }

    [Fact]
    public async Task An_agent_is_named_by_its_front_matter_not_its_file_name()
    {
        Personal("checks/style.md", "linter");

        var result = await Sut().PushAsync(Request(names: "linter"), CancellationToken.None);

        var entry = Assert.Single(result.Entries);
        Assert.Equal("linter", entry.Agent.Name);
        Assert.Equal("checks/style.md", entry.Agent.RelativePath);
        Assert.Equal(AgentPushStatus.Created, entry.Outcome.Status);
    }

    [Fact]
    public async Task A_file_without_a_name_is_refused_with_a_clear_message_and_never_sent()
    {
        Write(Path.Combine(Home, "agents", "nameless.md"), null, "body");

        var result = await Sut().PushAsync(Request(), CancellationToken.None);

        var outcome = Assert.Single(result.Entries).Outcome;
        Assert.Equal(AgentPushStatus.Refused, outcome.Status);
        Assert.Contains("nameless.md has no 'name' in its front matter", outcome.Message);
        Assert.Empty(_api.Pushed);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task The_hook_leaves_out_a_file_without_a_name_so_it_is_not_a_failed_backup_every_session()
    {
        Write(Path.Combine(Home, "agents", "nameless.md"), null, "body");
        Personal("reviewer.md", "reviewer");

        var result = await Sut().PushAsync(Request(fromHook: true), CancellationToken.None);

        Assert.Equal("reviewer", Assert.Single(result.Entries).Agent.Name);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task The_hook_takes_the_ledgers_word_for_an_unchanged_agent_with_no_request_at_all()
    {
        Personal("reviewer.md", "reviewer");
        await Sut().PushAsync(Request(), CancellationToken.None);
        _session = SessionLookups.Of(null);
        var metaBefore = _meta.MetaCalls;
        var listsBefore = _api.ListCalls;

        var result = await Sut().PushAsync(Request(fromHook: true), CancellationToken.None);

        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single(result.Entries).Outcome.Status);
        Assert.Single(_api.Pushed);
        Assert.Equal(listsBefore, _api.ListCalls);
        Assert.Equal(metaBefore, _meta.MetaCalls);
    }

    [Fact]
    public async Task An_edit_on_a_stale_copy_is_refused_naming_the_newer_version_and_remembered()
    {
        var file = Personal("reviewer.md", "reviewer");
        await Sut().PushAsync(Request(), CancellationToken.None);
        _api.PushFromElsewhere(null, "reviewer", "changed on machine A");
        Write(file, "reviewer", "changed on machine B");

        var result = await Sut().PushAsync(Request(), CancellationToken.None);

        var outcome = Assert.Single(result.Entries).Outcome;
        Assert.Equal(AgentPushStatus.Stale, outcome.Status);
        Assert.Equal(2, outcome.Version);
        Assert.Equal("Changed here and in the registry: the registry has v2, but this copy is based on v1. Nothing was overwritten.", outcome.Message);
        Assert.Equal(AgentPushService.Hash(File.ReadAllBytes(file)), _ledger.Get(Registry, file)!.RefusedHash);

        var pushes = _api.Pushed.Count;
        var fromHook = await Sut().PushAsync(Request(fromHook: true), CancellationToken.None);
        Assert.True(Assert.Single(fromHook.Entries).Outcome.Remembered);
        Assert.Equal(pushes, _api.Pushed.Count);
        Assert.Empty(Sut().Changed(Home, Repo, RegistryUrl));
    }

    [Fact]
    public async Task Force_replaces_a_newer_version_and_keeps_it_in_history()
    {
        var file = Personal("reviewer.md", "reviewer");
        await Sut().PushAsync(Request(), CancellationToken.None);
        _api.PushFromElsewhere(null, "reviewer", "changed on machine A");
        Write(file, "reviewer", "changed on machine B");

        var result = await Sut().PushAsync(Request(force: true), CancellationToken.None);

        var outcome = Assert.Single(result.Entries).Outcome;
        Assert.Equal(AgentPushStatus.Created, outcome.Status);
        Assert.Equal(3, outcome.Version);
        Assert.Contains("Replaced v2", outcome.Message);
        Assert.Equal([0, 1, 2], _api.Bases);
    }

    [Fact]
    public async Task A_copy_of_an_agent_deleted_in_the_registry_is_reported_and_not_uploaded()
    {
        var file = Personal("reviewer.md", "reviewer");
        await Sut().PushAsync(Request(), CancellationToken.None);
        _api.Delete(null, "reviewer");
        Write(file, "reviewer", "edited after the delete");

        var result = await Sut().PushAsync(Request(), CancellationToken.None);

        var outcome = Assert.Single(result.Entries).Outcome;
        Assert.Equal(AgentPushStatus.Removed, outcome.Status);
        Assert.Contains("was deleted from the registry (at v1)", outcome.Message);
        Assert.Contains("protostar agents push reviewer --force", outcome.Message);
        Assert.Single(_api.Pushed);
    }

    [Fact]
    public async Task A_registry_without_agents_is_named_too_old_before_anything_is_sent()
    {
        Personal("reviewer.md", "reviewer");
        _meta.Meta = MetaOnlyRegistry.Current with { Capabilities = MetaOnlyRegistry.Current.Capabilities!.Where(c => c != RegistryCapability.Agents).ToArray() };

        var result = await Sut().PushAsync(Request(), CancellationToken.None);

        Assert.Equal(AgentPushRunFailure.Incompatible, result.Failure);
        Assert.Equal("This registry is too old for agent backups. Update the registry.", result.Detail);
        Assert.Empty(_api.Pushed);
    }

    [Fact]
    public async Task Changed_lists_only_agents_whose_bytes_differ_from_the_ledger()
    {
        var reviewer = Personal("reviewer.md", "reviewer");
        Project("linter.md", "linter");
        await Sut().PushAsync(Request(), CancellationToken.None);
        Assert.Empty(Sut().Changed(Home, Repo, RegistryUrl));

        Write(reviewer, "reviewer", "edited");

        Assert.Equal("reviewer", Assert.Single(Sut().Changed(Home, Repo, RegistryUrl)).Name);
    }

    // A project agent whose record says it last synced at v1 of another project (backed up there while the folder was
    // unlinked), in a folder whose own project has an agent of that name at v1 too: the #138 repro, for agents.
    private string SyncedInAnotherProject()
    {
        var file = Project("linter.md", "linter");
        Sut().PushAsync(Request(), CancellationToken.None).GetAwaiter().GetResult();
        var other = Guid.NewGuid();
        Write(file, "linter", "edited while unlinked");
        _api.Publish(other, "linter.md", "linter", "edited while unlinked");
        _ledger.Record(Registry, file, new AgentLedgerEntry(AgentPushService.Hash(File.ReadAllBytes(file)), 1, "linter", other));
        Write(file, "linter", "edited after the re-link");
        return file;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_base_recorded_against_another_project_is_not_sent_to_the_folders_project(bool fromHook)
    {
        var file = SyncedInAnotherProject();
        _api.Bases.Clear();

        var outcome = Assert.Single((await Sut().PushAsync(Request(fromHook), CancellationToken.None)).Entries).Outcome;

        Assert.Equal(AgentPushStatus.Stale, outcome.Status);
        Assert.Equal([0], _api.Bases);
        Assert.Equal(
            "Changed here and in the registry: the registry has v1, but this copy last synced as another project's agent, not as this project's, " +
            "so it is based on none of its versions. Nothing was overwritten.", outcome.Message);
        Assert.Equal(AgentPushService.Hash(File.ReadAllBytes(file)), _ledger.Get(Registry, file)!.RefusedHash);

        // The ways out still work: keep mine replaces the folder's project's v1, on purpose.
        var forced = Assert.Single((await Sut().PushAsync(Request(force: true), CancellationToken.None)).Entries).Outcome;
        Assert.Equal((AgentPushStatus.Created, 2), (forced.Status, forced.Version));
    }

    [Fact]
    public async Task A_project_agent_whose_folders_project_cannot_be_told_is_not_sent_with_its_base()
    {
        SyncedInAnotherProject();
        _projects.ByFolder = false;
        var pushes = _api.Pushed.Count;

        var outcome = Assert.Single((await Sut().PushAsync(Request(fromHook: true), CancellationToken.None)).Entries).Outcome;

        Assert.Equal(AgentPushStatus.Failed, outcome.Status);
        Assert.StartsWith("Could not tell which project this folder is in now", outcome.Message);
        Assert.Equal(pushes, _api.Pushed.Count);
    }

    [Fact]
    public async Task The_hook_asks_nothing_for_an_unchanged_project_agent()
    {
        Project("linter.md", "linter");
        await Sut().PushAsync(Request(), CancellationToken.None);
        var calls = _projects.Calls;

        var outcome = Assert.Single((await Sut().PushAsync(Request(fromHook: true), CancellationToken.None)).Entries).Outcome;

        Assert.Equal(AgentPushStatus.Unchanged, outcome.Status);
        Assert.Equal(calls, _projects.Calls);
    }

    [Fact]
    public async Task A_record_of_a_project_agent_that_a_link_moved_follows_it_when_the_list_shows_the_same_version()
    {
        var file = Project("linter.md", "linter");
        await Sut().PushAsync(Request(), CancellationToken.None);
        var before = _ledger.Get(Registry, file)!;
        var elsewhere = Guid.NewGuid();
        _api.MoveProject(before.ProjectId, elsewhere, "linter");

        var result = await Sut().PushAsync(Request(), CancellationToken.None);

        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single(result.Entries).Outcome.Status);
        Assert.Equal(elsewhere, _ledger.Get(Registry, file)!.ProjectId);
    }

    // ----- keep both: agents push --as (cli#133) -----

    private AgentPushRequest As(string name, string newName) => Request(names: name) with { As = newName };

    [Fact]
    public async Task Keep_both_pushes_a_stale_edit_as_a_new_agent_in_its_own_file_and_leaves_the_original_alone()
    {
        var file = Personal("reviewer.md", "reviewer");
        await Sut().PushAsync(Request(), CancellationToken.None);
        _api.PushFromElsewhere(null, "reviewer", "changed on machine A");
        Write(file, "reviewer", "changed on machine B");

        var result = await Sut().PushAsync(As("reviewer", "reviewer-b"), CancellationToken.None);

        var moved = Path.Combine(Home, "agents", "reviewer-b.md");
        var outcome = Assert.Single(result.Entries).Outcome;
        Assert.Equal((AgentPushStatus.Created, 1), (outcome.Status, outcome.Version));
        Assert.Equal(
            $"Pushed as 'reviewer-b' (v1) and moved here to {moved}. `protostar agents pull reviewer` installs the registry's 'reviewer' back at {file}.",
            outcome.Message);
        Assert.False(File.Exists(file));
        Assert.Equal("---\nname: reviewer-b\ndescription: A test agent.\n---\nchanged on machine B\n", File.ReadAllText(moved));
        Assert.Equal(("reviewer-b.md", 0), (_api.Pushed[^1].Path, _api.Bases[^1]));
        Assert.Equal(new AgentLedgerEntry(AgentPushService.Hash(File.ReadAllBytes(moved)), 1, "reviewer-b", null), _ledger.Get(Registry, moved));
        Assert.Null(_ledger.Get(Registry, file));

        var theirs = (await _api.GetAgentContentAsync(Registry, "tok", "reviewer", null, null, CancellationToken.None)).Value!;
        Assert.Equal((2, "reviewer.md"), (theirs.Version, theirs.Path));
        Assert.Contains("changed on machine A", Encoding.UTF8.GetString(theirs.Content));

        // Nothing is left to back up: the new file is recorded, and the next run confirms it.
        Assert.Empty(Sut().Changed(Home, Repo, RegistryUrl));
        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome.Status);
    }

    [Fact]
    public async Task Keep_both_keeps_a_nested_file_in_its_folder_and_a_project_agent_in_its_project()
    {
        Personal("review/nested.md", "deep");
        Project("linter.md", "linter");

        await Sut().PushAsync(As("deep", "deep-2"), CancellationToken.None);
        await Sut().PushAsync(As("linter", "linter-2"), CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(Home, "agents", "review", "deep-2.md")));
        Assert.True(File.Exists(Path.Combine(Repo, ".claude", "agents", "linter-2.md")));
        Assert.Equal(["review/deep-2.md", "linter-2.md"], _api.Pushed.Select(p => p.Path));
        Assert.Null(_api.Pushed[0].Project);
        Assert.NotNull(_api.Pushed[1].Project);
    }

    [Fact]
    public async Task Keep_both_refuses_a_name_taken_here_or_in_the_registry_and_changes_nothing()
    {
        var file = Personal("reviewer.md", "reviewer");
        Personal("lint.md", "linter");
        Personal("free.md", "something-else");
        _api.Publish(null, "taken.md", "taken", "theirs");
        _api.Publish(null, "gone.md", "gone", "theirs");
        _api.Delete(null, "gone");
        var before = File.ReadAllText(file);

        async Task<string?> Refusal(string newName)
        {
            var result = await Sut().PushAsync(As("reviewer", newName), CancellationToken.None);
            Assert.Equal(AgentPushRunFailure.InvalidAs, result.Failure);
            return result.Detail;
        }

        Assert.Equal(
            $"'linter' is already taken: the personal agent at {Path.Combine(Home, "agents", "lint.md")} is called 'linter'. Nothing was pushed or changed. " +
            "Choose another name, such as 'linter-2'.", await Refusal("linter"));
        Assert.StartsWith("'taken' is already taken: the registry already has a personal agent named 'taken'.", await Refusal("taken"));
        Assert.StartsWith("'gone' is already taken: the registry had a personal agent named 'gone' (deleted at v1)", await Refusal("gone"));
        Assert.StartsWith($"'free' is already taken: {Path.Combine(Home, "agents", "free.md")} already exists.", await Refusal("free"));
        Assert.StartsWith("'a:b' cannot name an agent", await Refusal("a:b"));
        Assert.Equal("'reviewer' is already this agent's name. --as takes a different one.", await Refusal("reviewer"));
        Assert.Equal(before, File.ReadAllText(file));
        Assert.DoesNotContain(_api.Pushed, p => p.Path.Contains("reviewer"));
    }

    // ----- copies left behind by an unlink (cli#133, the agents' half of cli#129) -----

    private Guid RepoProject => SkillPushServiceTests.FakeRegistryApi.ProjectIdOf(Protostar.Cli.Projects.ProjectFacts.NotGit(Repo, Repo));

    // A project agent pulled at v1 while its folder was linked to another project, which still has it.
    private (string File, Guid Other) PulledWhileLinkedElsewhere()
    {
        var file = Project("linter.md", "linter");
        var other = Guid.NewGuid();
        _api.Publish(other, "linter.md", "linter", "You lint.");
        _ledger.Record(Registry, file, new AgentLedgerEntry(AgentPushService.Hash(File.ReadAllBytes(file)), 1, "linter", other));
        return (file, other);
    }

    [Fact]
    public async Task An_unedited_copy_pulled_while_linked_elsewhere_is_still_that_projects_and_unchanged()
    {
        var (_, other) = PulledWhileLinkedElsewhere();

        var outcome = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome;

        Assert.Equal((AgentPushStatus.Unchanged, (Guid?)other), (outcome.Status, outcome.ProjectId));
        Assert.Equal(
            "Still project app's agent: pulled while this folder was linked to it, and unchanged here since. " +
            "If you change it here, `protostar agents push` backs it up as this folder's project's agent instead.", outcome.Message);
        Assert.Empty(_api.Pushed);
    }

    [Fact]
    public async Task An_unedited_copy_whose_folders_project_has_its_own_agent_counts_as_that_ones()
    {
        PulledWhileLinkedElsewhere();
        _api.Publish(RepoProject, "linter.md", "linter", "the folder's own");

        var outcome = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome;

        Assert.Equal(AgentPushStatus.Stale, outcome.Status);
        Assert.Equal([0], _api.Bases);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_edited_copy_is_backed_up_as_the_folders_projects_and_the_hook_line_names_it(bool fromHook)
    {
        var (file, other) = PulledWhileLinkedElsewhere();
        Write(file, "linter", "edited after the unlink");

        var result = await Sut().PushAsync(Request(fromHook), CancellationToken.None);

        var outcome = Assert.Single(result.Entries).Outcome;
        Assert.Equal((AgentPushStatus.Created, (Guid?)RepoProject, (Guid?)other), (outcome.Status, outcome.ProjectId, outcome.LeftProject));
        Assert.Equal([0], _api.Bases);
        Assert.Contains(
            $"agent 'linter' backed up as v1 in project {RepoProject}, this folder's project. It last synced as an agent of another project",
            CapturePresenter.DescribeAgents(result));
        Assert.Equal(RepoProject, _ledger.Get(Registry, file)!.ProjectId);
    }

    [Fact]
    public void Moved_agent_records_follow_the_link_on_the_machine_that_ran_it()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        _ledger.Record(Registry, "/a.md", new AgentLedgerEntry("h", 1, "linter", from));
        _ledger.Record(Registry, "/b.md", new AgentLedgerEntry("h", 1, "other", from));

        MovedAgentLedger.Follow(_ledger, Registry, ["linter"], from, to);

        Assert.Equal(to, _ledger.Get(Registry, "/a.md")!.ProjectId);
        Assert.Equal(from, _ledger.Get(Registry, "/b.md")!.ProjectId);
    }

    [Fact]
    public async Task Session_end_hands_changed_agents_to_a_background_push_and_starts_nothing_otherwise()
    {
        var background = new SessionCaptureTests.FakeBackground();
        var changed = new FakeAgentPush { Answer = [new DiscoveredAgent { Name = "reviewer", Scope = AgentScope.Personal, Path = "/x.md", RelativePath = "x.md" }] };
        var payload = $"{{\"cwd\": {System.Text.Json.JsonSerializer.Serialize(_root)}}}";

        var handed = await new CaptureService(new NoSkills(), background, changed, new FakeClusterChoice(), SessionCaptureTests.FakeConfiguration.Of()).HandleAsync("SessionEnd", payload, CancellationToken.None);
        var idle = await new CaptureService(new NoSkills(), background, new FakeAgentPush(), new FakeClusterChoice(), SessionCaptureTests.FakeConfiguration.Of()).HandleAsync("SessionEnd", payload, CancellationToken.None);

        Assert.Equal(CaptureAction.ChangesHandedOff, handed.Action);
        Assert.Equal(1, handed.AgentsHandedOff);
        Assert.Equal([_root], background.AgentsStarted);
        Assert.Equal(CaptureAction.Ignored, idle.Action);
        Assert.Equal("protostar capture (SessionEnd): backing up 1 changed agent in the background.", CapturePresenter.Describe("SessionEnd", handed));
    }

    [Fact]
    public void The_background_agent_push_runs_agents_push_from_the_hook_in_the_sessions_folder()
    {
        var startInfo = BackgroundPush.AgentsStartInfo("protostar", "/home/me/src/widget", windows: false);

        Assert.Equal(["agents", "push", "--from-hook", "--project", "/home/me/src/widget"], startInfo.ArgumentList);
        Assert.True(startInfo.RedirectStandardInput);
        Assert.Equal(["agents", "push", "--from-hook", "--personal-only"], BackgroundPush.AgentsStartInfo("protostar", null, windows: false).ArgumentList);
    }

    [Fact]
    public async Task The_api_sends_one_file_part_named_by_its_path_and_maps_a_stale_problem()
    {
        string? body = null;
        using var api = new RegistryApi(new Stub(async request =>
        {
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent("{\"type\":\"https://protostar.dev/problems/stale-agent-version\",\"title\":\"stale\",\"currentVersion\":4}", Encoding.UTF8, "application/problem+json"),
            };
        }));

        var outcome = await api.PushAgentAsync(Registry, "tok", "review/reviewer.md", "---\nname: r\n---\n"u8.ToArray(), null, 3, Guid.Empty, CancellationToken.None);

        Assert.Equal(new AgentPushOutcome(AgentPushStatus.Stale, 4, "stale"), outcome);
        Assert.Contains("filename=\"review/reviewer.md\"", body);
        Assert.Contains("name=baseVersion\r\n\r\n3", body);
        Assert.DoesNotContain("name=project", body);
        Assert.DoesNotContain("name=machineId", body);
    }

    [Fact]
    public async Task The_api_names_this_machine_so_the_registry_credits_the_push_only_to_this_machines_sessions()
    {
        string? body = null;
        using var api = new RegistryApi(new Stub(async request =>
        {
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{\"version\":1}", Encoding.UTF8, "application/json") };
        }));
        var machine = Guid.NewGuid();

        await api.PushAgentAsync(Registry, "tok", "reviewer.md", "---\nname: r\n---\n"u8.ToArray(), null, 0, machine, CancellationToken.None);

        Assert.Contains($"name=machineId\r\n\r\n{machine}", body);
    }

    [Fact]
    public async Task A_registry_without_the_route_is_reported_as_too_old_not_as_a_status_code()
    {
        using var api = new RegistryApi(new Stub(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));

        var outcome = await api.PushAgentAsync(Registry, "tok", "r.md", [], null, 0, Guid.Empty, CancellationToken.None);

        Assert.Equal("This registry is too old for agent backups. Update the registry.", outcome.Message);
    }

    // ----- A copy with no sync record that equals a version of a removed agent (cli#141) -----

    private static RegistryMeta WithRemovedHashes => new()
    {
        ApiMajors = [1],
        Capabilities = [.. MetaOnlyRegistry.Current.Capabilities!, RegistryCapability.AgentTombstoneHashes],
    };

    // Pushes `file` from another machine, then forgets this machine's record of it: a byte-identical copy with no ledger.
    private async Task UnsyncedCopyOf(string file)
    {
        await Sut().PushAsync(Request(), CancellationToken.None);
        _ledger.Forget(Registry, file);
        _api.Pushed.Clear();
        _api.Bases.Clear();
    }

    [Fact]
    public async Task An_unsynced_copy_identical_to_a_renamed_agents_version_is_reported_not_uploaded()
    {
        _meta.Meta = WithRemovedHashes;
        var file = Personal("reviewer.md", "reviewer");
        await UnsyncedCopyOf(file);
        _api.Rename(null, "reviewer", "critic");

        var outcome = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome;

        Assert.Equal((AgentPushStatus.Removed, "critic", 1), (outcome.Status, outcome.RenamedTo, outcome.Version));
        Assert.StartsWith("This copy has no sync record here, but it is identical to v1 of 'reviewer', which was renamed to 'critic'", outcome.Message);
        Assert.Contains("`protostar agents pull` renames this copy to 'critic'", outcome.Message);
        Assert.Empty(_api.Pushed);
        Assert.Equal(new AgentLedgerEntry(AgentPushService.Hash(File.ReadAllBytes(file)), 1, "reviewer", null), _ledger.Get(Registry, file));
    }

    [Fact]
    public async Task An_unsynced_copy_identical_to_a_deleted_agents_version_is_reported_with_the_ways_out()
    {
        _meta.Meta = WithRemovedHashes;
        var file = Personal("oldie.md", "oldie");
        await UnsyncedCopyOf(file);
        _api.Delete(null, "oldie");

        var outcome = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome;

        Assert.Equal(AgentPushStatus.Removed, outcome.Status);
        Assert.Contains("which was deleted from the registry (at v1)", outcome.Message);
        Assert.Contains("protostar agents push oldie --force", outcome.Message);
        Assert.Contains("protostar agents dismiss oldie", outcome.Message);
        Assert.Empty(_api.Pushed);
    }

    [Fact]
    public async Task An_unsynced_project_copy_is_matched_against_its_folders_projects_removed_agent()
    {
        _meta.Meta = WithRemovedHashes;
        var file = Project("linter.md", "linter");
        var projectId = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome.ProjectId;
        _ledger.Forget(Registry, file);
        _api.Pushed.Clear();
        _api.Delete(projectId, "linter");

        var outcome = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome;

        Assert.Equal((AgentPushStatus.Removed, projectId), (outcome.Status, outcome.ProjectId));
        Assert.Empty(_api.Pushed);
    }

    [Fact]
    public async Task An_unsynced_copy_with_other_content_reusing_a_removed_name_is_still_a_new_agent()
    {
        _meta.Meta = WithRemovedHashes;
        var file = Personal("reviewer.md", "reviewer");
        await UnsyncedCopyOf(file);
        _api.Delete(null, "reviewer");
        Write(file, "reviewer", "a different reviewer, written later");

        var outcome = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome;

        Assert.Equal((AgentPushStatus.Created, 2), (outcome.Status, outcome.Version));
        Assert.Equal([0], _api.Bases);
    }

    [Fact]
    public async Task Force_restores_an_unsynced_copy_of_a_deleted_agent_as_a_new_agent()
    {
        _meta.Meta = WithRemovedHashes;
        var file = Personal("oldie.md", "oldie");
        await UnsyncedCopyOf(file);
        _api.Delete(null, "oldie");

        var outcome = Assert.Single((await Sut().PushAsync(Request(force: true), CancellationToken.None)).Entries).Outcome;

        Assert.Equal((AgentPushStatus.Created, 2), (outcome.Status, outcome.Version));
        Assert.StartsWith("Restored:", outcome.Message);
        Assert.Equal([0], _api.Bases);
    }

    [Fact]
    public async Task The_hook_reports_an_unsynced_copy_of_a_deleted_agent_once_without_a_list_and_then_costs_nothing()
    {
        _meta.Meta = WithRemovedHashes;
        var file = Personal("oldie.md", "oldie");
        await UnsyncedCopyOf(file);
        _api.Delete(null, "oldie");
        var lists = _api.ListCalls;

        var first = await Sut().PushAsync(Request(fromHook: true), CancellationToken.None);
        var changedAfter = Sut().Changed(Home, Repo, RegistryUrl);
        var second = await Sut().PushAsync(Request(fromHook: true), CancellationToken.None);

        Assert.Equal(AgentPushStatus.Removed, Assert.Single(first.Entries).Outcome.Status);
        Assert.Empty(changedAfter);
        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single(second.Entries).Outcome.Status);
        Assert.Equal(lists, _api.ListCalls); // the hook asks sync-state, never the list
        Assert.Empty(_api.Pushed);
    }

    [Fact]
    public async Task A_dismissed_copy_is_skipped_by_push_and_the_hook_before_any_request()
    {
        var file = Personal("oldie.md", "oldie");
        var hash = AgentPushService.Hash(File.ReadAllBytes(file));
        _ledger.Record(Registry, file, new AgentLedgerEntry(hash, 1, "oldie", null, DismissedHash: hash));
        _session = SessionLookups.Of(null);

        var command = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome;
        var hook = Assert.Single((await Sut().PushAsync(Request(fromHook: true), CancellationToken.None)).Entries).Outcome;

        Assert.Equal(AgentPushStatus.Skipped, command.Status);
        Assert.StartsWith("Dismissed:", command.Message);
        Assert.Equal(AgentPushStatus.Skipped, hook.Status);
        Assert.Empty(Sut().Changed(Home, Repo, RegistryUrl));
        Assert.Empty(_api.Pushed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_name_line_edit_is_refused_naming_agents_rename_and_remembered_so_the_hook_stops_offering_it(bool fromHook)
    {
        var file = Personal("reviewer.md", "reviewer");
        await Sut().PushAsync(Request(), CancellationToken.None);
        Write(file, "senior-reviewer", "You review code.");

        var outcome = Assert.Single((await Sut().PushAsync(Request(fromHook), CancellationToken.None)).Entries).Outcome;
        var again = Assert.Single((await Sut().PushAsync(Request(fromHook: true), CancellationToken.None)).Entries).Outcome;

        Assert.Equal((AgentPushStatus.Refused, false), (outcome.Status, outcome.Remembered));
        Assert.Contains("Run `protostar agents rename reviewer senior-reviewer` to rename the agent there and here", outcome.Message);
        Assert.Contains("put the name back and run `protostar agents push reviewer --as senior-reviewer`", outcome.Message);
        Assert.Single(_api.Pushed);
        Assert.Equal(["reviewer"], (await _api.ListAgentsAsync(Registry, "tok", CancellationToken.None)).Agents!.Select(a => a.Name));
        Assert.Equal(("reviewer", true), (_ledger.Get(Registry, file)!.Name, _ledger.Get(Registry, file)!.RefusedAsRename));
        Assert.Empty(Sut().Changed(Home, Repo, RegistryUrl));
        Assert.Equal((AgentPushStatus.Refused, true), (again.Status, again.Remembered));
        Assert.EndsWith("Refused earlier; not sent again until it changes.", again.Message);
    }

    [Fact]
    public async Task A_name_line_edit_matching_a_rename_already_made_in_the_registry_is_recorded_under_the_new_name()
    {
        var file = Personal("reviewer.md", "reviewer");
        await Sut().PushAsync(Request(), CancellationToken.None);
        _api.Rename(null, "reviewer", "senior-reviewer");
        Write(file, "senior-reviewer", "You review code.");

        var outcome = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome;

        Assert.Equal(AgentPushStatus.Unchanged, outcome.Status);
        Assert.Single(_api.Pushed);
        Assert.Equal(("senior-reviewer", 1), (_ledger.Get(Registry, file)!.Name, _ledger.Get(Registry, file)!.Version));
        Assert.Empty(Sut().Changed(Home, Repo, RegistryUrl));
    }

    [Fact]
    public async Task A_name_line_edit_of_a_deleted_agent_has_nothing_to_rename_and_force_backs_it_up_as_new()
    {
        var file = Personal("reviewer.md", "reviewer");
        await Sut().PushAsync(Request(), CancellationToken.None);
        _api.Delete(null, "reviewer");
        Write(file, "senior-reviewer", "You review code.");

        var refused = Assert.Single((await Sut().PushAsync(Request(), CancellationToken.None)).Entries).Outcome;
        _api.Bases.Clear();
        var forced = Assert.Single((await Sut().PushAsync(Request(force: true), CancellationToken.None)).Entries).Outcome;

        Assert.Equal(AgentPushStatus.Refused, refused.Status);
        Assert.Contains("'reviewer', which was deleted from the registry since, so there is no agent to rename", refused.Message);
        Assert.Contains("`protostar agents push senior-reviewer --force`", refused.Message);
        Assert.Equal((AgentPushStatus.Created, 1), (forced.Status, forced.Version));
        Assert.Equal([0], _api.Bases);
        Assert.Equal("senior-reviewer", _ledger.Get(Registry, file)!.Name);
    }

    [Fact]
    public async Task A_same_name_duplicate_is_refused_once_then_remembered_until_it_is_the_only_copy()
    {
        var real = Personal("real.md", "real");
        await Sut().PushAsync(Request(), CancellationToken.None);
        var first = Personal("dup-a.md", "dup");
        var second = Personal(Path.Combine("z", "dup-b.md"), "dup", "Different body");

        var fresh = await Sut().PushAsync(Request(fromHook: true), CancellationToken.None);
        var quiet = Sut().Changed(Home, Repo, RegistryUrl);
        Write(real, "real", "edited for real");
        var mixed = await Sut().PushAsync(Request(fromHook: true), CancellationToken.None);

        Assert.Equal((AgentPushStatus.Conflict, false), (fresh.Entries.Single(e => e.Agent.Path == second).Outcome.Status, fresh.Entries.Single(e => e.Agent.Path == second).Outcome.Remembered));
        Assert.Empty(quiet);
        var stuck = mixed.Entries.Single(e => e.Agent.Path == second).Outcome;
        Assert.Equal((AgentPushStatus.Conflict, true), (stuck.Status, stuck.Remembered));
        Assert.Equal(AgentPushStatus.Created, mixed.Entries.Single(e => e.Agent.Path == real).Outcome.Status);
        Assert.Equal(["dup-a.md", "real.md", "real.md"], _api.Pushed.Select(p => p.Path).Order(StringComparer.Ordinal));

        File.Delete(first);
        Assert.Equal(second, Assert.Single(Sut().Changed(Home, Repo, RegistryUrl)).Path);
    }

    [Fact]
    public async Task A_run_that_backed_up_a_change_is_recorded_as_a_success_noting_a_stuck_copy_but_a_new_refusal_fails_it()
    {
        Personal("dup-a.md", "dup");
        var second = Personal(Path.Combine("z", "dup-b.md"), "dup", "Different body");
        var real = Personal("real.md", "real");

        var fresh = CapturePresenter.Record(await Sut().PushAsync(Request(fromHook: true), CancellationToken.None), "x: line");
        Write(real, "real", "edited");
        var mixed = CapturePresenter.Record(await Sut().PushAsync(Request(fromHook: true), CancellationToken.None), "x: line");

        Assert.Equal((false, CaptureFailure.Refused), (fresh.Ok, fresh.Reason));
        Assert.True(mixed.Ok);
        Assert.Equal($"Still not backed up, refused earlier and not sent again until changed: 'dup' ({second}). `protostar agents push` says why and what to do.", mixed.Note);
    }

    [Fact]
    public async Task A_named_push_that_settles_its_agent_is_recorded_and_names_others_still_refused()
    {
        Personal("dup-a.md", "dup");
        var second = Personal(Path.Combine("z", "dup-b.md"), "dup", "Different body");
        var linter = Personal("linter.md", "linter");
        await Sut().PushAsync(Request(), CancellationToken.None);
        _api.PushFromElsewhere(null, "linter", "changed elsewhere");
        Write(linter, "linter", "changed here");
        var refused = await Sut().PushAsync(Request(names: "linter"), CancellationToken.None);
        var records = new List<CaptureRecord>();

        CapturePresenter.RecordSettled(refused, records.Add);
        CapturePresenter.RecordSettled(await Sut().PushAsync(Request(force: true, names: "linter"), CancellationToken.None), records.Add);

        var settled = Assert.Single(records);
        Assert.Equal((CaptureKind.Agents, true), (settled.Kind, settled.Ok));
        Assert.Contains($"'dup' ({second})", settled.Note);
    }

    [Fact]
    public void A_background_line_never_ends_in_two_periods()
    {
        var agent = new DiscoveredAgent { Name = "dup", Scope = AgentScope.Personal, Path = "/a/z/dup-b.md", RelativePath = "z/dup-b.md" };
        var result = new AgentPushRunResult(AgentPushRunFailure.None, null, Registry,
            [new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Stale, 2, "Nothing was overwritten. Refused earlier; not sent again until it changes.", Remembered: true)),
             new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Conflict, null, "Differs. Refused earlier; not sent again until it changes.", Remembered: true))]);

        var line = CapturePresenter.DescribeAgents(result);

        Assert.DoesNotContain("..", line);
        Assert.EndsWith("not sent again until it changes.", line);
    }

    [Fact]
    public async Task The_agent_list_reads_each_removed_names_version_hashes()
    {
        const string json = """
            {"agents":[],"removed":[{"name":"oldie","projectId":null,"lastVersion":2,"renamedTo":null,"removedAt":"2026-12-10T00:00:00Z",
              "versions":[{"version":1,"contentHash":"AA"},{"version":2,"contentHash":"BB"}]}]}
            """;
        using var api = new RegistryApi(new Stub(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) })));

        var list = await api.ListAgentsAsync(Registry, "tok", CancellationToken.None);

        Assert.Equal([new RegistryRemovedAgentVersion(1, "AA"), new RegistryRemovedAgentVersion(2, "BB")], Assert.Single(list.Removed).Versions);
    }

    private sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }

    private sealed class FakeTokens(Func<SessionLookup> session) : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(session());
    }

    private sealed class NoSkills : Protostar.Cli.Skills.ISkillPushService
    {
        public Task<Protostar.Cli.Skills.SkillPushRunResult> PushAsync(Protostar.Cli.Skills.SkillPushRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>An <see cref="IAgentPushService"/> whose <see cref="Changed"/> answers <see cref="Answer"/>; pushing is not expected.</summary>
    internal sealed class FakeAgentPush : IAgentPushService
    {
        public IReadOnlyList<DiscoveredAgent> Answer { get; init; } = [];

        public Task<AgentPushRunResult> PushAsync(AgentPushRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IReadOnlyList<DiscoveredAgent> Changed(string? harnessHome, string? projectStart, string? registry) => Answer;
    }

    internal sealed class FakeAgentLedger : IAgentLedger
    {
        private readonly Dictionary<string, AgentLedgerEntry> _entries = new(StringComparer.Ordinal);

        public AgentLedgerEntry? Get(Uri registry, string filePath) => _entries.GetValueOrDefault(filePath);

        public void Record(Uri registry, string filePath, AgentLedgerEntry entry) => _entries[filePath] = entry;

        public IReadOnlyDictionary<string, AgentLedgerEntry> Entries(Uri registry) => _entries;

        public void Forget(Uri registry, string filePath) => _entries.Remove(filePath);
    }
}
