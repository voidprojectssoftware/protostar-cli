using System.Text;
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
/// Contract tests for <see cref="IAgentPullService"/> and <see cref="AgentInstaller"/>: real Claude Code discovery in a temp
/// harness home (this machine) against an in-memory registry that other machines push to.
/// </summary>
public sealed class AgentPullTests : IDisposable
{
    private const string RegistryUrl = "https://registry.test";
    private static readonly Uri Registry = new(RegistryUrl);
    private readonly string _root = Path.GetFullPath(Directory.CreateTempSubdirectory("pstar-agent-pull-").FullName);
    private readonly AgentPushTests.FakeAgentLedger _ledger = new();
    private readonly FakeAgentApi _api = new();
    private readonly MetaOnlyRegistry _meta = new();
    private readonly FakeProjects _projects = new() { ByFolder = true };

    public AgentPullTests() => Directory.CreateDirectory(Home);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Home => Path.Combine(_root, "home", ".claude");

    private string Agents => Path.Combine(Home, "agents");

    private string Repo => Path.Combine(_root, "repo");

    private Guid RepoProject => FakeRegistryApi.ProjectIdOf(ProjectFacts.NotGit(Repo, Repo));

    private static readonly StoredToken Token = new() { Registry = RegistryUrl, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) };

    private HarnessCatalog Catalog => new([new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand())]);

    private AgentPullService Sut(ISyncStateAnswers? answers = null) => new(Catalog, new Tokens(), _api, new RegistryCapabilities(_meta), _ledger, new FakeFacts(), _projects, new FakeMachine(), new CheckoutBranches(), answers ?? ModelSyncState.Of(_api, _ledger));

    private AgentPushService Push(ISyncStateAnswers? answers = null) => new(Catalog, new Tokens(), _api, new RegistryCapabilities(_meta), _ledger, new FakeFacts(), new FakeMachine(), _projects, new CheckoutBranches(), new FakeMachineRegistration(), answers ?? ModelSyncState.Of(_api, _ledger));

    private Task<AgentPullRunResult> Pull(bool force = false, string? project = null, int? version = null, params string[] names) =>
        Sut().PullAsync(new AgentPullRequest(names, null, Home, RegistryUrl, force, project, version), CancellationToken.None);

    private Task<AgentRemoteResult> Remote(string? project = null) =>
        Sut().CompareAsync(new AgentRemoteRequest(null, Home, RegistryUrl, project), CancellationToken.None);

    private static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task With_a_registry_that_decides_sync_state_its_answer_is_the_copys_state_and_a_push_then_pull_asks_once()
    {
        Write(Path.Combine(Agents, "reviewer.md"), FakeAgentApi.File("reviewer", "v1"));
        Write(Path.Combine(Agents, "critic.md"), FakeAgentApi.File("critic", "v1"));
        await Push().PushAsync(new AgentPushRequest([], null, Home, null, RegistryUrl), CancellationToken.None);
        File.AppendAllText(Path.Combine(Agents, "critic.md"), "Edited here.\n");
        var registry = new FakeSyncStateApi
        {
            Answer = q => q.Name == "reviewer" ? new SyncStateAnswer(RegistrySyncState.Stale, true) : new SyncStateAnswer(RegistrySyncState.Edited, true),
        };
        var answers = new SyncStateAnswers(registry);

        var push = await Push(answers).PushAsync(new AgentPushRequest([], null, Home, null, RegistryUrl), CancellationToken.None);
        var pull = await Sut(answers).PullAsync(new AgentPullRequest([], null, Home, RegistryUrl), CancellationToken.None);
        var remote = await Sut(answers).CompareAsync(new AgentRemoteRequest(null, Home, RegistryUrl), CancellationToken.None);

        // critic: pushed as v2 here, so the pull and the list after it know it is up to date without asking again.
        // reviewer: unchanged since v1, which the CLI would call up to date; the registry says stale, and that wins.
        Assert.Equal(AgentPushStatus.Created, push.Entries.Single(e => e.Agent.Name == "critic").Outcome.Status);
        Assert.Equal(AgentPullStatus.UpToDate, pull.Entries.Single(e => e.Name == "critic").Status);
        Assert.Equal(AgentPullStatus.ChangedBoth, pull.Entries.Single(e => e.Name == "reviewer").Status);
        Assert.Equal(
            [("critic", AgentSyncState.UpToDate), ("reviewer", AgentSyncState.ChangedBoth)],
            remote.Agents.Select(a => (a.Name, a.State)).Order().ToArray());
        Assert.Equal(["critic", "reviewer"], Assert.Single(registry.Requests).Select(q => q.Name).Order().ToArray());
    }

    [Fact]
    public async Task With_a_registry_that_decides_sync_state_a_copy_a_push_recognised_as_a_removed_version_is_not_asked_about_again()
    {
        _meta.Meta = new RegistryMeta
        {
            ApiMajors = [1],
            Capabilities = [.. MetaOnlyRegistry.Current.Capabilities!, RegistryCapability.AgentTombstoneHashes, RegistryCapability.SyncState],
        };
        var path = Write(Path.Combine(Agents, "orphan.md"), FakeAgentApi.File("orphan", "v1"));
        var registry = new FakeSyncStateApi
        {
            Answer = q => q.BaseVersion == 0
                ? new SyncStateAnswer(RegistrySyncState.CopyOfRemoved, null, LastVersion: 1, CopyOfVersion: 1)
                : new SyncStateAnswer(RegistrySyncState.NotInRegistry, null),
        };
        var answers = new SyncStateAnswers(registry);

        var push = await Push(answers).PushAsync(new AgentPushRequest([], null, Home, null, RegistryUrl), CancellationToken.None);
        var remote = await Sut(answers).CompareAsync(new AgentRemoteRequest(null, Home, RegistryUrl), CancellationToken.None);

        // The push records the copy as synced at v1; what the registry says of that record is known, so the list does not ask.
        Assert.Equal(AgentPushStatus.Removed, Assert.Single(push.Entries).Outcome.Status);
        Assert.Equal(1, _ledger.Get(Registry, path)!.Version);
        Assert.Equal(AgentSyncState.RemovedInRegistry, Assert.Single(remote.Agents, a => a.Name == "orphan").State);
        Assert.Single(registry.Requests);
        Assert.Empty(_api.Pushed);
    }

    [Fact]
    public async Task With_a_registry_that_decides_sync_state_a_copy_whose_name_line_now_says_another_agent_is_asked_about_once()
    {
        var path = Write(Path.Combine(Agents, "helper.md"), FakeAgentApi.File("helper", "v1"));
        await Push().PushAsync(new AgentPushRequest([], null, Home, null, RegistryUrl), CancellationToken.None);
        _api.Publish(null, "critic.md", "critic", "v1");
        File.WriteAllText(path, File.ReadAllText(path).Replace("name: helper", "name: critic"));
        var registry = new FakeSyncStateApi();
        var answers = new SyncStateAnswers(registry);

        await Sut(answers).CompareAsync(new AgentRemoteRequest(null, Home, RegistryUrl), CancellationToken.None);
        await Sut(answers).PullAsync(new AgentPullRequest([], null, Home, RegistryUrl), CancellationToken.None);

        // Asked as it synced (helper v1), and as the agent its name line now names (critic, the same version): the pull
        // compares it with the registry's critic under that name, and finds the answer already there.
        var asked = Assert.Single(registry.Requests);
        Assert.Contains(asked, q => (q.Name, q.BaseVersion) == ("helper", 1));
        Assert.Contains(asked, q => (q.Name, q.BaseVersion) == ("critic", 1));
    }

    [Fact]
    public async Task Missing_agents_are_installed_at_the_registrys_path_and_a_second_pull_changes_nothing()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "You review.");
        _api.Publish(null, "review/security.md", "security-reviewer", "You check security.");

        var first = await Pull();
        var written = File.GetLastWriteTimeUtc(Path.Combine(Agents, "review", "security.md"));
        var second = await Pull();

        Assert.Equal([AgentPullStatus.Installed, AgentPullStatus.Installed], first.Entries.Select(e => e.Status));
        Assert.Equal(FakeAgentApi.File("security-reviewer", "You check security."), File.ReadAllText(Path.Combine(Agents, "review", "security.md")));
        Assert.Equal(1, _ledger.Get(Registry, Path.Combine(Agents, "reviewer.md"))!.Version);
        Assert.All(second.Entries, e => Assert.Equal(AgentPullStatus.UpToDate, e.Status));
        Assert.Equal(written, File.GetLastWriteTimeUtc(Path.Combine(Agents, "review", "security.md")));
        Assert.Equal(2, _api.Downloads.Count);
    }

    [Fact]
    public async Task Remote_shows_each_agents_scope_version_and_whether_this_machine_has_it()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        _api.Publish(null, "planner.md", "planner", "v1");
        _api.Publish(RepoProject, "linter.md", "linter", "v1");
        await Pull();
        _api.PushFromElsewhere(null, "reviewer", "v2");
        _api.Publish(null, "new.md", "newcomer", "v1");
        Write(Path.Combine(Agents, "planner.md"), FakeAgentApi.File("planner", "edited here"));
        Write(Path.Combine(Agents, "mine.md"), FakeAgentApi.File("mine", "never pushed"));

        var result = await Remote();

        var states = result.Agents.ToDictionary(a => a.Name, a => (a.State, a.Remote?.Version, a.Project));
        Assert.Equal((AgentSyncState.UpdateAvailable, 2, (string?)null), states["reviewer"]);
        Assert.Equal((AgentSyncState.LocalChanges, 1, (string?)null), states["planner"]);
        Assert.Equal((AgentSyncState.NotInstalled, 1, (string?)null), states["newcomer"]);
        Assert.Equal((AgentSyncState.LocalOnly, (int?)null, (string?)null), states["mine"]);
        Assert.DoesNotContain("linter", states.Keys); // personal agents only: project agents are left out, not listed as another project's
    }

    [Fact]
    public async Task An_unedited_older_copy_is_updated_and_an_edited_one_is_never_overwritten_without_force()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        _api.Publish(null, "planner.md", "planner", "v1");
        await Pull();
        _api.PushFromElsewhere(null, "reviewer", "v2");
        var planner = Write(Path.Combine(Agents, "planner.md"), FakeAgentApi.File("planner", "my edit"));

        var result = await Pull();

        var byName = result.Entries.ToDictionary(e => e.Name);
        Assert.Equal(AgentPullStatus.Updated, byName["reviewer"].Status);
        Assert.Equal(2, byName["reviewer"].Version);
        Assert.Contains("v2", File.ReadAllText(Path.Combine(Agents, "reviewer.md")));
        Assert.Equal(AgentPullStatus.LocalChanges, byName["planner"].Status);
        Assert.Contains("my edit", File.ReadAllText(planner));
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task An_edit_on_an_older_copy_is_changed_both_ways_and_force_takes_the_registrys()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        await Pull();
        _api.PushFromElsewhere(null, "reviewer", "v2 from A");
        var file = Write(Path.Combine(Agents, "reviewer.md"), FakeAgentApi.File("reviewer", "edit on B"));

        var kept = await Pull();
        var forced = await Pull(force: true, names: "reviewer");

        Assert.Equal(AgentPullStatus.ChangedBoth, Assert.Single(kept.Entries).Status);
        var entry = Assert.Single(forced.Entries);
        Assert.Equal(AgentPullStatus.Updated, entry.Status);
        Assert.Equal("Local changes were overwritten (--force).", entry.Message);
        Assert.Contains("v2 from A", File.ReadAllText(file));
        Assert.Equal(2, _ledger.Get(Registry, file)!.Version);
    }

    [Fact]
    public async Task A_stale_push_refusal_shows_as_changed_both_on_the_pull()
    {
        var file = Write(Path.Combine(Agents, "reviewer.md"), FakeAgentApi.File("reviewer", "v1"));
        await Push().PushAsync(new AgentPushRequest([], null, Home, null, RegistryUrl), CancellationToken.None);
        _api.PushFromElsewhere(null, "reviewer", "v2 from A");
        Write(file, FakeAgentApi.File("reviewer", "edit on B"));
        var push = await Push().PushAsync(new AgentPushRequest([], null, Home, null, RegistryUrl), CancellationToken.None);

        var result = await Pull();

        Assert.Equal(AgentPushStatus.Stale, Assert.Single(push.Entries).Outcome.Status);
        Assert.Equal(AgentPullStatus.ChangedBoth, Assert.Single(result.Entries).Status);
        Assert.Contains("edit on B", File.ReadAllText(file));
    }

    [Fact]
    public async Task A_file_at_the_registrys_path_that_is_another_agent_is_a_conflict_even_with_force()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        var other = Write(Path.Combine(Agents, "reviewer.md"), FakeAgentApi.File("something-else", "not this agent"));

        var result = await Pull(force: true);

        var entries = result.Entries.Where(e => e.Name == "reviewer").ToList();
        var entry = Assert.Single(entries);
        Assert.Equal(AgentPullStatus.Conflict, entry.Status);
        Assert.Contains("already exists and is not this agent", entry.Message);
        Assert.Contains("not this agent", File.ReadAllText(other));
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task An_unedited_copy_follows_a_rename_in_place_and_stays_quiet_afterwards()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        await Pull();
        _api.Rename(null, "reviewer", "code-reviewer");
        var file = Path.Combine(Agents, "reviewer.md");

        var remote = await Remote();
        var result = await Pull();
        var again = await Pull();
        var push = await Push().PushAsync(new AgentPushRequest([], null, Home, null, RegistryUrl), CancellationToken.None);

        // The file is listed once, under the registry's name (cli#143), not also as a copy gone from the registry.
        var listed = Assert.Single(remote.Agents);
        Assert.Equal(("code-reviewer", AgentSyncState.UpdateAvailable), (listed.Name, listed.State));
        Assert.Equal("The copy here is named 'reviewer'; `protostar agents pull` renames it to match.", listed.Note);
        Assert.Equal(AgentPullStatus.FollowedRename, Assert.Single(result.Entries, e => e.Name == "reviewer").Status);
        Assert.Equal(AgentPullStatus.UpToDate, Assert.Single(result.Entries, e => e.Name == "code-reviewer").Status);
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(file));
        Assert.Equal("code-reviewer", Assert.Single(again.Entries).Name);
        Assert.Equal(AgentPullStatus.UpToDate, Assert.Single(again.Entries).Status);
        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single(push.Entries).Outcome.Status);
        Assert.Empty(_api.Pushed);
    }

    // ----- a sync-state request the registry fails, and the one follow-up round (cli#372) -----

    [Fact]
    public async Task A_sync_state_request_the_registry_fails_stops_the_pull_before_anything_is_written()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        await Pull();
        _api.PushFromElsewhere(null, "reviewer", "v2");
        _api.Publish(null, "critic.md", "critic", "v1");
        var file = Path.Combine(Agents, "reviewer.md");
        var before = _ledger.Get(Registry, file);
        var downloads = _api.Downloads.Count;
        var answers = ModelSyncState.Of(_api, _ledger);
        answers.Fail = true;

        var result = await Sut(answers).PullAsync(new AgentPullRequest([], null, Home, RegistryUrl), CancellationToken.None);

        Assert.Equal(AgentPullRunFailure.SyncStateFailed, result.Failure);
        Assert.False(result.Succeeded);
        Assert.Empty(result.Entries);
        Assert.Contains("500", result.Detail);
        Assert.Equal(FakeAgentApi.File("reviewer", "v1"), File.ReadAllText(file));
        Assert.False(File.Exists(Path.Combine(Agents, "critic.md")));
        Assert.Equal(before, _ledger.Get(Registry, file));
        Assert.Equal(downloads, _api.Downloads.Count);
    }

    [Fact]
    public async Task A_copy_a_pull_renamed_to_follow_a_rename_is_asked_about_again_in_one_follow_up_request()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        await Pull();
        _api.Rename(null, "reviewer", "code-reviewer");
        _api.PushFromElsewhere(null, "code-reviewer", "v2");
        var file = Path.Combine(Agents, "reviewer.md");
        var answers = ModelSyncState.Of(_api, _ledger);

        var result = await Sut(answers).PullAsync(new AgentPullRequest([], null, Home, RegistryUrl), CancellationToken.None);

        Assert.Equal(AgentPullStatus.FollowedRename, Assert.Single(result.Entries, e => e.Name == "reviewer").Status);
        Assert.Equal(AgentPullStatus.Updated, Assert.Single(result.Entries, e => e.Name == "code-reviewer").Status);
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v2"), File.ReadAllText(file));
        Assert.Equal(2, answers.Requests.Count);
        Assert.Contains(answers.Requests[1], q => q.Name == "code-reviewer");
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task A_renamed_copy_the_follow_up_request_gets_no_answer_for_is_reported_unknown_and_left_as_it_is()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        await Pull();
        _api.Rename(null, "reviewer", "code-reviewer");
        _api.PushFromElsewhere(null, "code-reviewer", "v2");
        var file = Path.Combine(Agents, "reviewer.md");
        var answers = ModelSyncState.Of(_api, _ledger);
        answers.FailFrom = 2;

        var result = await Sut(answers).PullAsync(new AgentPullRequest([], null, Home, RegistryUrl), CancellationToken.None);

        var unknown = Assert.Single(result.Entries, e => e.Name == "code-reviewer");
        Assert.Equal(AgentPullStatus.Unknown, unknown.Status);
        Assert.Contains("asking again failed", unknown.Message);
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(file));
        Assert.Equal(2, answers.Requests.Count);
        Assert.False(result.Succeeded);
        Assert.Contains("unknown, left as it is", AgentPullPresenter.Describe(unknown));
    }

    [Fact]
    public async Task An_edited_copy_of_a_renamed_agent_is_kept_and_reported()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        await Pull();
        _api.Rename(null, "reviewer", "code-reviewer");
        var file = Write(Path.Combine(Agents, "reviewer.md"), FakeAgentApi.File("reviewer", "my edit"));

        var result = await Pull();

        var kept = Assert.Single(result.Entries, e => e.Name == "reviewer");
        Assert.Equal(AgentPullStatus.RemovedInRegistry, kept.Status);
        Assert.Contains("this copy has changes made here, so it was not renamed", kept.Message);
        Assert.Contains("my edit", File.ReadAllText(file));
        Assert.Equal(AgentPullStatus.Conflict, Assert.Single(result.Entries, e => e.Name == "code-reviewer").Status);
    }

    [Fact]
    public async Task A_fresh_machine_installs_a_renamed_agent_under_its_new_name()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        _api.Rename(null, "reviewer", "code-reviewer");

        var result = await Pull();
        var again = await Remote();

        Assert.Equal(AgentPullStatus.Installed, Assert.Single(result.Entries).Status);
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(Path.Combine(Agents, "reviewer.md")));
        Assert.Equal(AgentSyncState.UpToDate, Assert.Single(again.Agents).State);
    }

    [Fact]
    public async Task A_copy_of_a_deleted_agent_is_kept_and_never_deleted()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        await Pull();
        _api.Delete(null, "reviewer");

        var result = await Pull();

        var entry = Assert.Single(result.Entries);
        Assert.Equal(AgentPullStatus.RemovedInRegistry, entry.Status);
        Assert.Contains("Deleted from the registry (at v1)", entry.Message);
        Assert.True(File.Exists(Path.Combine(Agents, "reviewer.md")));
    }

    [Fact]
    public async Task Project_agents_go_into_this_folders_project_and_other_projects_are_never_written()
    {
        Directory.CreateDirectory(Repo);
        _api.Publish(RepoProject, "linter.md", "linter", "v1");
        _api.Publish(Guid.NewGuid(), "other.md", "other", "v1");

        var result = await Pull(project: Repo);

        Assert.Equal(AgentPullStatus.Installed, Assert.Single(result.Entries, e => e.Name == "linter").Status);
        Assert.True(File.Exists(Path.Combine(Repo, ".claude", "agents", "linter.md")));
        Assert.Equal(AgentPullStatus.OtherProject, Assert.Single(result.Entries, e => e.Name == "other").Status);
        Assert.False(File.Exists(Path.Combine(Repo, ".claude", "agents", "other.md")));
        Assert.False(File.Exists(Path.Combine(Agents, "linter.md")));
    }

    [Fact]
    public async Task A_registry_without_agent_downloads_is_named_too_old_before_anything_is_written()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        _meta.Meta = MetaOnlyRegistry.Current with { Capabilities = MetaOnlyRegistry.Current.Capabilities!.Where(c => c != RegistryCapability.AgentContent).ToArray() };

        var result = await Pull();

        Assert.Equal(AgentPullRunFailure.RegistryTooOld, result.Failure);
        Assert.Equal("This registry is too old for reading agents. Update the registry.", result.Detail);
        Assert.False(Directory.Exists(Agents));
    }

    [Fact]
    public async Task Version_installs_an_earlier_version_and_says_how_to_make_it_current()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        _api.PushFromElsewhere(null, "reviewer", "v2");

        var result = await Pull(version: 1, names: "reviewer");

        var entry = Assert.Single(result.Entries);
        Assert.Equal((AgentPullStatus.Installed, 1), (entry.Status, entry.Version));
        Assert.Contains("`protostar agents push reviewer --force` makes it current", entry.Message);
        Assert.Contains("v1", File.ReadAllText(Path.Combine(Agents, "reviewer.md")));
        Assert.Equal(AgentSyncState.UpdateAvailable, Assert.Single((await Remote()).Agents).State);
    }

    [Fact]
    public async Task A_project_agent_moved_by_a_link_elsewhere_is_followed_even_after_it_moved_on()
    {
        Directory.CreateDirectory(Repo);
        var file = Write(Path.Combine(Repo, ".claude", "agents", "linter.md"), FakeAgentApi.File("linter", "v1"));
        await Push().PushAsync(new AgentPushRequest([], null, Home, Repo, RegistryUrl), CancellationToken.None);
        var elsewhere = Guid.NewGuid();
        _api.MoveProject(RepoProject, elsewhere, "linter");
        _api.PushFromElsewhere(elsewhere, "linter", "v2");

        var result = await Push().PushAsync(new AgentPushRequest([], null, Home, Repo, RegistryUrl), CancellationToken.None);

        Assert.Equal(AgentPushStatus.Unchanged, Assert.Single(result.Entries).Outcome.Status);
        Assert.Equal(elsewhere, _ledger.Get(Registry, file)!.ProjectId);
        Assert.Empty(_api.Downloads); // the registry's answer says where it moved; nothing is downloaded to tell
    }

    // A project agent pulled at v1 while the repo was linked to another project, which still has it (cli#133).
    private (string File, Guid Other) PulledWhileLinkedElsewhere()
    {
        var other = Guid.NewGuid();
        var file = Write(Path.Combine(Repo, ".claude", "agents", "linter.md"), FakeAgentApi.File("linter", "v1"));
        _api.Publish(other, "linter.md", "linter", "v1");
        _ledger.Record(Registry, file, new AgentLedgerEntry(AgentPushService.Hash(File.ReadAllBytes(file)), 1, "linter", other));
        return (file, other);
    }

    [Fact]
    public async Task An_unedited_copy_pulled_while_linked_elsewhere_is_compared_with_and_updated_from_that_project()
    {
        var (file, other) = PulledWhileLinkedElsewhere();
        _api.PushFromElsewhere(other, "linter", "v2");

        var remote = Assert.Single((await Remote(Repo)).Agents, a => a.Name == "linter" && a.LocalPath is not null);
        Assert.Equal((AgentSyncState.UpdateAvailable, "app"), (remote.State, remote.Project));
        Assert.StartsWith("Still project app's agent", remote.Note);

        var pulled = Assert.Single((await Pull(project: Repo)).Entries, e => e.Name == "linter" && e.Path == file);
        Assert.Equal((AgentPullStatus.Updated, 2), (pulled.Status, pulled.Version));
        Assert.Equal(FakeAgentApi.File("linter", "v2"), File.ReadAllText(file));
        Assert.Equal(other, _ledger.Get(Registry, file)!.ProjectId);
    }

    [Fact]
    public async Task An_edited_copy_pulled_while_linked_elsewhere_is_only_here_and_says_why()
    {
        var (file, _) = PulledWhileLinkedElsewhere();
        Write(file, FakeAgentApi.File("linter", "edited after the unlink"));

        var remote = Assert.Single((await Remote(Repo)).Agents, a => a.Name == "linter" && a.LocalPath is not null);

        Assert.Equal(AgentSyncState.LocalOnly, remote.State);
        Assert.Equal(
            "Last synced as project app's agent, which this folder is no longer in (it was in that project when this copy last synced), but it has changed " +
            "here since, so it now belongs to this folder's project. `protostar agents push` backs it up there.", remote.Note);
    }

    [Fact]
    public void The_installer_refuses_a_download_that_does_not_match_its_hash_and_writes_nothing()
    {
        var content = new RemoteAgentContent { Name = "reviewer", Version = 1, Path = "reviewer.md", ContentHash = new string('0', 64), Content = "---\nname: reviewer\n---\n"u8.ToArray() };

        var ex = Assert.Throws<AgentInstallException>(() => AgentInstaller.Install(Agents, Path.Combine(Agents, "reviewer.md"), content, "reviewer"));

        Assert.Contains("does not match its checksum", ex.Message);
        Assert.False(Directory.Exists(Agents));
    }

    [Theory]
    [InlineData("../escape.md")]
    [InlineData("/etc/passwd.md")]
    [InlineData("a/../../b.md")]
    [InlineData("C:/x.md")]
    [InlineData("notes.txt")]
    public void An_unsafe_registry_path_is_never_turned_into_a_place_to_write(string path) =>
        Assert.Null(AgentInstaller.PathFor(Agents, path));

    [Fact]
    public void The_installer_never_writes_outside_the_agents_folder()
    {
        var bytes = "---\nname: x\n---\n"u8.ToArray();
        var content = new RemoteAgentContent { Name = "x", Version = 1, Path = "x.md", ContentHash = AgentPushService.Hash(bytes), Content = bytes };

        Assert.Throws<AgentInstallException>(() => AgentInstaller.Install(Agents, Path.Combine(_root, "x.md"), content, "x"));
        Assert.False(File.Exists(Path.Combine(_root, "x.md")));
    }

    [Fact]
    public void Naming_rewrites_only_the_name_line_and_keeps_a_matching_file_byte_for_byte()
    {
        var same = Encoding.UTF8.GetBytes("---\r\nname: reviewer\r\ndescription: d\r\n---\r\nbody\r\n");

        Assert.Same(same, AgentInstaller.Named(same, "reviewer"));
        Assert.Equal("---\r\nname: code-reviewer\r\ndescription: d\r\n---\r\nbody\r\n", Encoding.UTF8.GetString(AgentInstaller.Named(same, "code-reviewer")));
    }

    // ----- A copy with no sync record, and dismissing a removed copy (cli#141) -----

    private static RegistryMeta WithRemovedHashes => new()
    {
        ApiMajors = [1],
        Capabilities = [.. MetaOnlyRegistry.Current.Capabilities!, RegistryCapability.AgentTombstoneHashes],
    };

    private Task<AgentPullRunResult> Dismiss(params string[] names) =>
        Sut().DismissAsync(new AgentPullRequest(names, null, Home, RegistryUrl), CancellationToken.None);

    [Fact]
    public async Task An_unsynced_copy_of_a_renamed_agent_follows_the_rename_and_is_never_installed_twice()
    {
        _meta.Meta = WithRemovedHashes;
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        var file = Write(Path.Combine(Agents, "reviewer.md"), FakeAgentApi.File("reviewer", "v1"));
        _api.Rename(null, "reviewer", "code-reviewer");

        var remote = await Remote();
        var result = await Pull();
        var again = await Pull();

        // The file is listed once, under the registry's name (cli#143), not also as a copy gone from the registry.
        var listed = Assert.Single(remote.Agents);
        Assert.Equal(("code-reviewer", AgentSyncState.UpdateAvailable), (listed.Name, listed.State));
        Assert.Equal("The copy here is named 'reviewer'; `protostar agents pull` renames it to match.", listed.Note);
        Assert.Equal(AgentPullStatus.FollowedRename, Assert.Single(result.Entries, e => e.Name == "reviewer").Status);
        Assert.Equal(AgentPullStatus.UpToDate, Assert.Single(result.Entries, e => e.Name == "code-reviewer").Status);
        Assert.Equal(FakeAgentApi.File("code-reviewer", "v1"), File.ReadAllText(file));
        Assert.Equal(["reviewer.md"], Directory.GetFiles(Agents).Select(Path.GetFileName));
        Assert.Equal(AgentPullStatus.UpToDate, Assert.Single(again.Entries).Status);
        Assert.Empty(_api.Downloads);
    }

    [Fact]
    public async Task An_unsynced_copy_of_a_deleted_agent_is_kept_and_offers_dismiss()
    {
        _meta.Meta = WithRemovedHashes;
        _api.Publish(null, "oldie.md", "oldie", "v1");
        Write(Path.Combine(Agents, "oldie.md"), FakeAgentApi.File("oldie", "v1"));
        _api.Delete(null, "oldie");

        var entry = Assert.Single((await Pull()).Entries);

        Assert.Equal((AgentPullStatus.RemovedInRegistry, false), (entry.Status, entry.Dismissed));
        Assert.Contains("This copy has no sync record here, but it is identical to v1", entry.Message);
        Assert.Contains("`protostar agents dismiss oldie`", entry.Message);
    }

    [Fact]
    public async Task Dismiss_settles_a_kept_copy_until_it_is_edited()
    {
        _meta.Meta = WithRemovedHashes;
        _api.Publish(null, "oldie.md", "oldie", "v1");
        var file = Write(Path.Combine(Agents, "oldie.md"), FakeAgentApi.File("oldie", "v1"));
        _api.Delete(null, "oldie");

        var dismissed = await Dismiss("oldie");
        var pulled = await Pull();
        Write(file, FakeAgentApi.File("oldie", "edited after the dismiss"));
        var afterEdit = await Pull();

        var entry = Assert.Single(dismissed.Entries);
        Assert.True(entry.Dismissed);
        Assert.Contains("Dismissed: kept here as it is, unsynced", entry.Message);
        Assert.Equal(AgentPushService.Hash(Encoding.UTF8.GetBytes(FakeAgentApi.File("oldie", "v1"))), _ledger.Get(Registry, file)!.DismissedHash);
        Assert.True(Assert.Single(pulled.Entries).Dismissed);
        Assert.Empty(new Protostar.Cli.Setup.SetupStepResult(Protostar.Cli.Setup.SetupStep.Agents, Protostar.Cli.Setup.SetupOutcome.AlreadyDone) { AgentPull = pulled }.AgentDecisions);
        Assert.False(Assert.Single(afterEdit.Entries).Dismissed);
        Assert.Equal(FakeAgentApi.File("oldie", "edited after the dismiss"), File.ReadAllText(file));
    }

    [Fact]
    public async Task A_dismissed_copy_of_a_renamed_agent_is_never_renamed()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        await Pull();
        _api.Rename(null, "reviewer", "code-reviewer");
        var file = Path.Combine(Agents, "reviewer.md");

        await Dismiss("reviewer");
        var result = await Pull();

        Assert.True(Assert.Single(result.Entries, e => e.Name == "reviewer").Dismissed);
        Assert.Equal(FakeAgentApi.File("reviewer", "v1"), File.ReadAllText(file));
    }

    [Fact]
    public async Task Dismissing_a_copy_of_an_agent_still_in_the_registry_changes_nothing()
    {
        _api.Publish(null, "reviewer.md", "reviewer", "v1");
        await Pull();

        var result = await Dismiss("reviewer");

        Assert.Equal((AgentPullRunFailure.NothingToDismiss, "reviewer"), (result.Failure, result.Detail));
        Assert.Null(_ledger.Get(Registry, Path.Combine(Agents, "reviewer.md"))!.DismissedHash);
    }

    private sealed class Tokens : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(SessionLookups.Of(Token));
    }
}
