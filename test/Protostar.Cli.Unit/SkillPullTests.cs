using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;
using Xunit;
using static Protostar.Cli.Unit.SkillPushServiceTests;

namespace Protostar.Cli.Unit;

/// <summary>
/// Contract tests for <see cref="ISkillPullService"/>: the real Claude Code harness over a temporary config
/// root, with in-memory fakes for the session, the registry, and the ledger.
/// </summary>
public sealed class SkillPullServiceTests : IDisposable
{
    private const string Registry = "https://registry.test";
    private static readonly Uri RegistryUri = new(Registry);

    private readonly string _home = Directory.CreateTempSubdirectory("pstar-pull-").FullName;
    private readonly FakeLedger _ledger = new();
    private readonly FakeRegistryApi _api = new();
    private readonly FakeProjectApi _projects = new();
    private readonly string _repos = Path.GetFullPath(Directory.CreateTempSubdirectory("pstar-pull-repos-").FullName);

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        foreach (var file in Directory.EnumerateFiles(_repos, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_repos, recursive: true);
    }

    private string SkillsDir => Path.Combine(_home, "skills");

    private ISkillPullService Build(StoredToken? session = null) => Build(_api, session);

    private ISkillPullService Build(FakeRegistryApi api, StoredToken? session = null, bool noSession = false, SessionLookup? lookup = null, ISyncStateAnswers? answers = null)
    {
        var harness = new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());
        var catalog = new HarnessCatalog([harness]);
        return new SkillPullService(catalog, new Tokens(lookup ?? SessionLookups.Of(noSession ? null : session ?? Session())), api, new RegistryCapabilities(api), _ledger, new ProjectFactsResolver(), _projects, new FakeMachine(), new CheckoutBranches(), answers ?? ModelSyncState.Of(api, _ledger));
    }

    private static StoredToken Session(bool expired = false) => new()
    {
        Registry = Registry,
        AccessToken = "token-1",
        ExpiresAtUtc = expired ? DateTimeOffset.UtcNow.AddMinutes(-5) : DateTimeOffset.UtcNow.AddHours(1),
    };

    private SkillPullRequest Pull(params string[] names) => new(names, null, _home, Registry);

    private SkillRemoteRequest Remote() => new(null, _home, Registry);

    private static string Manifest(string name, string body = "body") => $"---\nname: {name}\ndescription: d\n---\n{body}";

    // Puts a skill version in the fake registry and returns its files.
    private RegistrySkillContent Publish(string name, int version, params (string Path, string Text)[] files)
    {
        var all = files.Length == 0 ? [("SKILL.md", Manifest(name))] : files;
        var registryFiles = all
            .Select(f => new RegistrySkillFile(f.Path, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(f.Text))), Encoding.UTF8.GetBytes(f.Text)))
            .ToList();
        var hash = SkillFileReader.RegistryHash(registryFiles.Select(f => new SkillUploadFile(f.RelativePath, f.Content)));
        var content = new RegistrySkillContent(name, version, hash, registryFiles);

        _api.Skills.RemoveAll(s => s.Name == name);
        _api.Skills.Add(new RegistrySkill(name, "d", version, hash, DateTimeOffset.UtcNow));
        _api.Contents[name] = content;
        return content;
    }

    private string Local(string dir, params (string Path, string Text)[] files)
    {
        var root = Path.Combine(SkillsDir, dir);
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        return root;
    }

    private void RecordSynced(string path, int version) =>
        _ledger.Record(RegistryUri, path, new SkillLedgerEntry(SkillFileReader.Hash(SkillFileReader.Read(path)), version));

    private void RecordSyncedAs(string path, string name, int version) =>
        _ledger.Record(RegistryUri, path, new SkillLedgerEntry(SkillFileReader.Hash(SkillFileReader.Read(path)), version, name));

    // A's side of a rename: the registry's skill is now `hello`, with the renamed SKILL.md pushed as v2.
    private void RenamedInRegistry(string from, string to, int lastVersion, string body = "body")
    {
        Publish(to, lastVersion + 1, ("SKILL.md", Manifest(to, body)));
        _api.Removed.Add(new RegistryRemovedSkill(from, null, lastVersion, to));
    }

    [Fact]
    public async Task With_a_registry_that_decides_sync_state_its_answer_is_the_copys_state_and_one_request_serves_list_and_pull()
    {
        Publish("tidy", 1);
        var path = Local("tidy", ("SKILL.md", Manifest("tidy")));
        RecordSynced(path, 1);
        Publish("tidy", 2, ("SKILL.md", Manifest("tidy", "v2")));
        var registry = new FakeSyncStateApi
        {
            Answer = q => q.Name == "tidy" ? new SyncStateAnswer(RegistrySyncState.Stale, true) : new SyncStateAnswer(RegistrySyncState.NotInRegistry, null),
        };
        var answers = new SyncStateAnswers(registry);

        var remote = await Build(_api, answers: answers).CompareAsync(Remote(), CancellationToken.None);
        var pull = await Build(_api, answers: answers).PullAsync(Pull(), CancellationToken.None);

        // The copy is unchanged since v1, but the registry's answer is the state, whatever the files suggest.
        Assert.Equal(SkillSyncState.ChangedBoth, remote.Skills.Single(s => s.Name == "tidy").State);
        Assert.Equal(SkillPullStatus.ChangedBoth, pull.Entries.Single(e => e.Name == "tidy").Status);
        Assert.Equal(Manifest("tidy"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
        var asked = Assert.Single(registry.Requests);
        Assert.Equal(
            SyncStateQuestion.Of(SyncItemKind.Skill, "tidy", null, 1, SkillFileReader.RegistryHash(SkillFileReader.Read(path))),
            Assert.Single(asked));
    }

    [Fact]
    public async Task With_a_registry_that_decides_sync_state_a_copy_it_says_was_renamed_is_gone_from_the_registry()
    {
        // The registry lists no 'tidy' and this fake keeps no tombstone for it: only the answer says where it went.
        var path = Local("tidy", ("SKILL.md", Manifest("tidy")));
        RecordSynced(path, 1);
        var registry = new FakeSyncStateApi { Answer = _ => new SyncStateAnswer(RegistrySyncState.Removed, false, LastVersion: 1, RenamedTo: "neat") };

        var remote = await Build(_api, answers: new SyncStateAnswers(registry)).CompareAsync(Remote(), CancellationToken.None);

        var gone = remote.Skills.Single(s => s.Name == "tidy");
        Assert.Equal(SkillSyncState.RemovedInRegistry, gone.State);
        Assert.Contains("Renamed to 'neat' in the registry (at v1)", gone.Note);
    }

    [Fact]
    public async Task Pull_renames_an_unedited_copy_of_a_renamed_skill_and_the_registry_skill_then_matches_it()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RecordSyncedAs(path, "greet-user", 1);
        RenamedInRegistry("greet-user", "hello", 1);

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        var followed = result.Entries.Single(e => e.Name == "greet-user");
        Assert.Equal(SkillPullStatus.FollowedRename, followed.Status);
        Assert.Contains("Renamed here to 'hello'", followed.Message);
        Assert.Equal(SkillPullStatus.UpToDate, result.Entries.Single(e => e.Name == "hello").Status);
        Assert.False(Directory.Exists(path));
        Assert.Equal(Manifest("hello"), File.ReadAllText(Path.Combine(SkillsDir, "hello", "SKILL.md")));
        Assert.Null(_ledger.Get(RegistryUri, path));
        Assert.Equal(("hello", 2), (_ledger.Get(RegistryUri, Path.Combine(SkillsDir, "hello"))!.Name, _ledger.Get(RegistryUri, Path.Combine(SkillsDir, "hello"))!.Version));
        Assert.Empty(_api.Downloaded);
        Assert.True(result.Succeeded);
    }

    // ----- a sync-state request the registry fails, and the one follow-up round (cli#372) -----

    [Fact]
    public async Task A_sync_state_request_the_registry_fails_stops_the_pull_before_anything_is_written()
    {
        Publish("tidy", 1);
        var path = Local("tidy", ("SKILL.md", Manifest("tidy")));
        RecordSynced(path, 1);
        Publish("tidy", 2, ("SKILL.md", Manifest("tidy", "v2")));
        Publish("fresh", 1);
        var before = _ledger.Get(RegistryUri, path);
        var answers = ModelSyncState.Of(_api, _ledger);
        answers.Fail = true;

        var result = await Build(_api, answers: answers).PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullRunFailure.SyncStateFailed, result.Failure);
        Assert.False(result.Succeeded);
        Assert.Empty(result.Entries);
        Assert.Contains("500", result.Detail);
        Assert.Equal(Manifest("tidy"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
        Assert.False(Directory.Exists(Path.Combine(SkillsDir, "fresh")));
        Assert.Equal(before, _ledger.Get(RegistryUri, path));
        Assert.Empty(_api.Downloaded);
    }

    [Fact]
    public async Task A_copy_a_pull_renamed_to_follow_a_rename_is_asked_about_again_in_one_follow_up_request()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RecordSyncedAs(path, "greet-user", 1);
        RenamedInRegistry("greet-user", "hello", 1);
        Publish("hello", 3, ("SKILL.md", Manifest("hello", "v3")));
        var answers = ModelSyncState.Of(_api, _ledger);

        var result = await Build(_api, answers: answers).PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.FollowedRename, result.Entries.Single(e => e.Name == "greet-user").Status);
        Assert.Equal((SkillPullStatus.Updated, 3), (result.Entries.Single(e => e.Name == "hello").Status, result.Entries.Single(e => e.Name == "hello").Version));
        Assert.Equal(Manifest("hello", "v3"), File.ReadAllText(Path.Combine(SkillsDir, "hello", "SKILL.md")));
        Assert.Equal(2, answers.Requests.Count);
        Assert.Contains(answers.Requests[1], q => q.Name == "hello");
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task A_renamed_copy_the_follow_up_request_gets_no_answer_for_is_reported_unknown_and_left_as_it_is()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RecordSyncedAs(path, "greet-user", 1);
        RenamedInRegistry("greet-user", "hello", 1);
        Publish("hello", 3, ("SKILL.md", Manifest("hello", "v3")));
        var answers = ModelSyncState.Of(_api, _ledger);
        answers.FailFrom = 2;

        var result = await Build(_api, answers: answers).PullAsync(Pull(), CancellationToken.None);

        var unknown = result.Entries.Single(e => e.Name == "hello");
        Assert.Equal(SkillPullStatus.Unknown, unknown.Status);
        Assert.Contains("asking again failed", unknown.Message);
        Assert.Equal(Manifest("hello"), File.ReadAllText(Path.Combine(SkillsDir, "hello", "SKILL.md")));
        Assert.Equal(2, answers.Requests.Count);
        Assert.False(result.Succeeded);
        Assert.Contains("unknown, left as it is", SkillPullPresenter.Describe(unknown));
    }

    [Fact]
    public async Task Pull_renames_an_unsynced_copy_identical_to_a_version_of_a_renamed_skill()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RenamedInRegistry("greet-user", "hello", 1);
        _api.Removed[^1] = _api.Removed[^1] with { Versions = [new RegistryRemovedVersion(1, SkillFileReader.RegistryHash(SkillFileReader.Read(path)))] };

        var remote = await Build().CompareAsync(Remote(), CancellationToken.None);
        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        var gone = remote.Skills.Single(c => c.Name == "greet-user");
        Assert.Equal(SkillSyncState.RemovedInRegistry, gone.State);
        Assert.Contains("no sync record here, but it is identical to v1", gone.Note);
        Assert.Equal(SkillPullStatus.FollowedRename, result.Entries.Single(e => e.Name == "greet-user").Status);
        Assert.Equal(SkillPullStatus.UpToDate, result.Entries.Single(e => e.Name == "hello").Status);
        Assert.False(Directory.Exists(path));
        Assert.Equal(("hello", 2), (_ledger.Get(RegistryUri, Path.Combine(SkillsDir, "hello"))!.Name, _ledger.Get(RegistryUri, Path.Combine(SkillsDir, "hello"))!.Version));
    }

    [Fact]
    public async Task Pull_leaves_an_unsynced_copy_with_other_content_alone_as_only_here()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user", "a later, different skill")));
        RenamedInRegistry("greet-user", "hello", 1);
        _api.Removed[^1] = _api.Removed[^1] with { Versions = [new RegistryRemovedVersion(1, "0000")] };

        var remote = await Build().CompareAsync(Remote(), CancellationToken.None);

        Assert.Equal(SkillSyncState.LocalOnly, remote.Skills.Single(c => c.Name == "greet-user").State);
        Assert.True(Directory.Exists(path));
    }

    [Fact]
    public async Task Pull_gives_the_exact_steps_for_an_edited_copy_of_a_renamed_skill_and_dismiss_settles_it()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RecordSyncedAs(path, "greet-user", 1);
        File.AppendAllText(Path.Combine(path, "SKILL.md"), "\nmy edit");
        RenamedInRegistry("greet-user", "hello", 1);

        var before = await Build().PullAsync(Pull(), CancellationToken.None);
        var dismissed = await Build().DismissAsync(Pull("greet-user"), CancellationToken.None);
        var after = await Build().PullAsync(Pull(), CancellationToken.None);

        var kept = before.Entries.Single(e => e.Name == "greet-user");
        Assert.Contains($"diff -r {ShellWord.Quote(path)} {ShellWord.Quote(Path.Combine(SkillsDir, "hello"))}", kept.Message);
        Assert.Contains("run `protostar skills push hello`, then delete", kept.Message);
        Assert.Contains("`protostar skills dismiss greet-user`", kept.Message);
        Assert.False(kept.Dismissed);
        Assert.True(Assert.Single(dismissed.Entries).Dismissed);
        var settled = after.Entries.Single(e => e.Name == "greet-user");
        Assert.Equal((SkillPullStatus.RemovedInRegistry, true), (settled.Status, settled.Dismissed));
        Assert.Contains("Dismissed: kept here as it is", settled.Message);
        Assert.EndsWith("my edit", File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Fact]
    public async Task Dismiss_refuses_a_skill_that_is_not_a_copy_of_a_removed_one()
    {
        Local("notes", ("SKILL.md", Manifest("notes")));

        var result = await Build().DismissAsync(Pull("notes"), CancellationToken.None);

        Assert.Equal((SkillPullRunFailure.NothingToDismiss, "notes"), (result.Failure, result.Detail));
    }

    [Fact]
    public async Task Pull_updates_a_renamed_copy_when_the_registry_moved_on_after_the_rename()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RecordSyncedAs(path, "greet-user", 1);
        RenamedInRegistry("greet-user", "hello", 1, body: "changed after the rename");

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.FollowedRename, result.Entries.Single(e => e.Name == "greet-user").Status);
        Assert.Equal(SkillPullStatus.Updated, result.Entries.Single(e => e.Name == "hello").Status);
        Assert.Equal(Manifest("hello", "changed after the rename"), File.ReadAllText(Path.Combine(SkillsDir, "hello", "SKILL.md")));
    }

    [Fact]
    public async Task Pull_keeps_an_edited_copy_of_a_renamed_skill_under_its_old_name()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RecordSyncedAs(path, "greet-user", 1);
        File.AppendAllText(Path.Combine(path, "SKILL.md"), "\nmy edit");
        RenamedInRegistry("greet-user", "hello", 1);

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        var kept = result.Entries.Single(e => e.Name == "greet-user");
        Assert.Equal(SkillPullStatus.RemovedInRegistry, kept.Status);
        Assert.Contains("was not renamed", kept.Message);
        Assert.EndsWith("my edit", File.ReadAllText(Path.Combine(path, "SKILL.md")));
        Assert.Equal(SkillPullStatus.Installed, result.Entries.Single(e => e.Name == "hello").Status);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task Pull_leaves_a_renamed_copy_alone_when_the_new_name_is_already_here()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RecordSyncedAs(path, "greet-user", 1);
        RenamedInRegistry("greet-user", "hello", 1);
        Local("hello", ("SKILL.md", Manifest("hello")));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        var kept = result.Entries.Single(e => e.Name == "greet-user");
        Assert.Equal(SkillPullStatus.RemovedInRegistry, kept.Status);
        Assert.Contains("'hello' is already here", kept.Message);
        Assert.Equal(Manifest("greet-user"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Fact]
    public async Task Pull_keeps_a_copy_of_a_deleted_skill_and_never_deletes_it()
    {
        var path = Local("tidy", ("SKILL.md", Manifest("tidy")));
        RecordSyncedAs(path, "tidy", 1);
        _api.Removed.Add(new RegistryRemovedSkill("tidy", null, 1, null));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        var kept = Assert.Single(result.Entries);
        Assert.Equal(SkillPullStatus.RemovedInRegistry, kept.Status);
        Assert.Contains("Deleted from the registry (at v1)", kept.Message);
        Assert.Contains("protostar skills push tidy --force", kept.Message);
        Assert.True(File.Exists(Path.Combine(path, "SKILL.md")));
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task Pull_keeps_an_unedited_copy_of_a_deleted_skill_when_a_new_skill_took_its_name()
    {
        var path = Local("tidy", ("SKILL.md", Manifest("tidy", "old tidy")));
        RecordSyncedAs(path, "tidy", 1);
        Publish("tidy", 3, ("SKILL.md", Manifest("tidy", "brand-new tidy")));
        _api.Skills[^1] = _api.Skills[^1] with { FirstVersion = 3 };

        var result = await Build().PullAsync(Pull(), CancellationToken.None);
        var forced = await Build().PullAsync(Pull("tidy") with { Force = true }, CancellationToken.None);

        var kept = Assert.Single(result.Entries);
        Assert.Equal(SkillPullStatus.RemovedInRegistry, kept.Status);
        Assert.Contains("earlier skill named 'tidy'", kept.Message);
        Assert.Equal(SkillPullStatus.Updated, Assert.Single(forced.Entries).Status);
        Assert.Equal(Manifest("tidy", "brand-new tidy"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Fact]
    public async Task A_named_pull_does_not_touch_copies_of_removed_skills()
    {
        var path = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RecordSyncedAs(path, "greet-user", 1);
        RenamedInRegistry("greet-user", "hello", 1);

        var result = await Build().PullAsync(Pull("hello"), CancellationToken.None);

        Assert.Equal(SkillPullStatus.Installed, Assert.Single(result.Entries).Status);
        Assert.True(Directory.Exists(path));
    }

    [Fact]
    public async Task Remote_shows_a_copy_of_a_removed_skill_as_gone_from_the_registry_not_as_never_backed_up()
    {
        var tidy = Local("tidy", ("SKILL.md", Manifest("tidy")));
        RecordSyncedAs(tidy, "tidy", 1);
        _api.Removed.Add(new RegistryRemovedSkill("tidy", null, 1, null));
        var greet = Local("greet-user", ("SKILL.md", Manifest("greet-user")));
        RecordSyncedAs(greet, "greet-user", 1);
        RenamedInRegistry("greet-user", "hello", 1);
        Local("never", ("SKILL.md", Manifest("never")));

        var result = await Build().CompareAsync(Remote(), CancellationToken.None);

        var states = result.Skills.ToDictionary(s => s.Name, s => s);
        Assert.Equal(SkillSyncState.RemovedInRegistry, states["tidy"].State);
        Assert.Equal(SkillSyncState.RemovedInRegistry, states["greet-user"].State);
        Assert.Contains("`protostar skills pull` renames this copy", states["greet-user"].Note);
        Assert.Equal(SkillSyncState.LocalOnly, states["never"].State);
        Assert.True(Directory.Exists(greet));
    }

    [Fact]
    public async Task Pull_installs_a_registry_skill_that_is_not_here()
    {
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha")), ("scripts/run.sh", "#!/bin/sh\necho hi"));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        var entry = Assert.Single(result.Entries);
        Assert.Equal(SkillPullStatus.Installed, entry.Status);
        Assert.Equal(2, entry.Version);
        Assert.Equal(Manifest("alpha"), File.ReadAllText(Path.Combine(SkillsDir, "alpha", "SKILL.md")));
        Assert.Equal("#!/bin/sh\necho hi", File.ReadAllText(Path.Combine(SkillsDir, "alpha", "scripts", "run.sh")));
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task A_held_skill_is_left_in_the_registry_and_the_rest_are_installed()
    {
        // cli#307: new from another machine, and the person said no.
        Publish("alpha", 1, ("SKILL.md", Manifest("alpha")));
        Publish("beta", 1, ("SKILL.md", Manifest("beta")));

        var result = await Build().PullAsync(Pull() with { Held = [("beta", null)] }, CancellationToken.None);

        Assert.Equal("alpha", Assert.Single(result.Entries).Name);
        Assert.False(Directory.Exists(Path.Combine(SkillsDir, "beta")));
    }

    [Fact]
    public async Task Pull_records_the_installed_content_so_a_later_push_sees_it_unchanged()
    {
        Publish("alpha", 3);

        await Build().PullAsync(Pull(), CancellationToken.None);

        var path = Path.Combine(SkillsDir, "alpha");
        var recorded = _ledger.Get(RegistryUri, Path.GetFullPath(path));
        Assert.NotNull(recorded);
        Assert.Equal(SkillFileReader.Hash(SkillFileReader.Read(path)), recorded.ContentHash);
        Assert.Equal(3, recorded.Version);
    }

    [Fact]
    public async Task Pull_leaves_an_identical_skill_alone()
    {
        Publish("alpha", 1);
        var path = Local("alpha", ("SKILL.md", Manifest("alpha")));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.UpToDate, Assert.Single(result.Entries).Status);
        Assert.Empty(_api.Downloaded);
        Assert.NotNull(_ledger.Get(RegistryUri, path));
    }

    [Fact]
    public async Task Pull_updates_an_unedited_older_copy_and_removes_files_the_new_version_dropped()
    {
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "old")), ("old.md", "gone"));
        RecordSynced(path, 1);
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "new")));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.Updated, Assert.Single(result.Entries).Status);
        Assert.Equal(Manifest("alpha", "new"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
        Assert.False(File.Exists(Path.Combine(path, "old.md")));
    }

    [Fact]
    public async Task Pull_keeps_a_skill_changed_here_and_in_the_registry_unless_forced()
    {
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "old")));
        RecordSynced(path, 1);
        File.WriteAllText(Path.Combine(path, "SKILL.md"), Manifest("alpha", "my edit"));
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "new")));

        var kept = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.ChangedBoth, Assert.Single(kept.Entries).Status);
        Assert.Equal(Manifest("alpha", "my edit"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
        Assert.True(kept.Succeeded);

        var forced = await Build().PullAsync(Pull() with { Force = true }, CancellationToken.None);

        var entry = Assert.Single(forced.Entries);
        Assert.Equal(SkillPullStatus.Updated, entry.Status);
        Assert.NotNull(entry.Message);
        Assert.Equal(Manifest("alpha", "new"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Fact]
    public async Task Pull_keeps_a_skill_edited_here_when_the_registry_has_not_moved()
    {
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "v2")));
        RecordSynced(path, 2);
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "v2")));
        File.WriteAllText(Path.Combine(path, "SKILL.md"), Manifest("alpha", "my edit"));

        var remote = await Build().CompareAsync(Remote(), CancellationToken.None);
        var kept = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillSyncState.LocalChanges, Assert.Single(remote.Skills).State);
        Assert.Equal(SkillPullStatus.LocalChanges, Assert.Single(kept.Entries).Status);
    }

    // ----- Changed here and in the registry (#52) -----

    [Fact]
    public async Task Remote_shows_a_copy_changed_here_and_in_the_registry_with_the_version_it_is_based_on()
    {
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "v1")));
        RecordSynced(path, 1);
        File.WriteAllText(Path.Combine(path, "SKILL.md"), Manifest("alpha", "B's edit"));
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "A's edit")));

        var result = await Build().CompareAsync(Remote(), CancellationToken.None);

        var alpha = Assert.Single(result.Skills);
        Assert.Equal(SkillSyncState.ChangedBoth, alpha.State);
        Assert.Equal(1, alpha.LocalVersion);
        Assert.Equal(2, alpha.Remote!.Version);
    }

    [Fact]
    public async Task Pull_force_keeps_theirs_and_clears_the_refusal()
    {
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "mine")));
        var hash = SkillFileReader.Hash(SkillFileReader.Read(path));
        _ledger.Record(RegistryUri, path, new SkillLedgerEntry("synced", 1, "alpha", null, hash, 2));
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "theirs")));

        var pulled = await Build().PullAsync(Pull() with { Force = true }, CancellationToken.None);

        var entry = Assert.Single(pulled.Entries);
        Assert.Equal(SkillPullStatus.Updated, entry.Status);
        Assert.Contains("overwritten", entry.Message);
        Assert.Equal(Manifest("alpha", "theirs"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
        var recorded = _ledger.Get(RegistryUri, path)!;
        Assert.Equal(2, recorded.Version);
        Assert.Null(recorded.RefusedHash);
    }

    // ----- Pull an earlier version (#52) -----

    [Fact]
    public async Task Pull_version_installs_an_earlier_version_into_a_fresh_home()
    {
        _api.History["alpha@1"] = Publish("alpha", 1, ("SKILL.md", Manifest("alpha", "A's lost edit")));
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "B's edit")));

        var result = await Build().PullAsync(Pull("alpha") with { Version = 1 }, CancellationToken.None);

        var entry = Assert.Single(result.Entries);
        Assert.Equal((SkillPullStatus.Installed, 1), (entry.Status, entry.Version));
        Assert.Equal(1, result.Version);
        var path = Path.Combine(SkillsDir, "alpha");
        Assert.Equal(Manifest("alpha", "A's lost edit"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
        Assert.Equal(1, _ledger.Get(RegistryUri, path)!.Version);
    }

    [Fact]
    public async Task Pull_version_replaces_an_unedited_copy_and_says_how_to_make_it_current()
    {
        _api.History["alpha@1"] = Publish("alpha", 1, ("SKILL.md", Manifest("alpha", "v1")));
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "v2")));
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "v2")));
        RecordSynced(path, 2);

        var result = await Build().PullAsync(Pull("alpha") with { Version = 1 }, CancellationToken.None);

        var entry = Assert.Single(result.Entries);
        Assert.Equal((SkillPullStatus.Updated, 1), (entry.Status, entry.Version));
        Assert.Contains("push alpha --force", entry.Message);
        Assert.Equal(Manifest("alpha", "v1"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Fact]
    public async Task Pull_version_keeps_local_changes_unless_forced()
    {
        _api.History["alpha@1"] = Publish("alpha", 1, ("SKILL.md", Manifest("alpha", "v1")));
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "v2")));
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "v2")));
        RecordSynced(path, 2);
        File.WriteAllText(Path.Combine(path, "SKILL.md"), Manifest("alpha", "my edit"));

        var kept = await Build().PullAsync(Pull("alpha") with { Version = 1 }, CancellationToken.None);
        Assert.Equal(SkillPullStatus.LocalChanges, Assert.Single(kept.Entries).Status);
        Assert.Equal(Manifest("alpha", "my edit"), File.ReadAllText(Path.Combine(path, "SKILL.md")));

        var forced = await Build().PullAsync(Pull("alpha") with { Version = 1, Force = true }, CancellationToken.None);
        Assert.Equal(SkillPullStatus.Updated, Assert.Single(forced.Entries).Status);
        Assert.Equal(Manifest("alpha", "v1"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Fact]
    public async Task Pull_version_of_a_copy_that_already_matches_it_writes_nothing_and_records_that_version()
    {
        _api.History["alpha@1"] = Publish("alpha", 1, ("SKILL.md", Manifest("alpha", "v1")));
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "v2")));
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "v1")));

        var result = await Build().PullAsync(Pull("alpha") with { Version = 1 }, CancellationToken.None);

        Assert.Equal(SkillPullStatus.UpToDate, Assert.Single(result.Entries).Status);
        Assert.Equal(1, _ledger.Get(RegistryUri, path)!.Version);
    }

    [Fact]
    public async Task Pull_version_never_writes_a_conflict_even_with_force()
    {
        _api.History["foo@1"] = Publish("foo", 1);
        Publish("foo", 2, ("SKILL.md", Manifest("foo", "v2")));
        var path = Local("foo", ("SKILL.md", Manifest("bar")));

        var result = await Build().PullAsync(Pull("foo") with { Version = 1, Force = true }, CancellationToken.None);

        Assert.Equal(SkillPullStatus.Conflict, Assert.Single(result.Entries).Status);
        Assert.Equal(Manifest("bar"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Theory]
    [InlineData(new string[0], 1, "name exactly one")]
    [InlineData(new[] { "alpha", "beta" }, 1, "name exactly one")]
    [InlineData(new[] { "alpha" }, 0, "1 or more")]
    public async Task Version_needs_one_skill_name_and_a_version_number(string[] names, int version, string message)
    {
        Publish("alpha", 1);

        var pull = await Build().PullAsync(Pull(names) with { Version = version }, CancellationToken.None);
        var remote = await Build().CompareAsync(Remote() with { Names = names, Version = version }, CancellationToken.None);

        Assert.Equal((SkillPullRunFailure.InvalidVersion, SkillPullRunFailure.InvalidVersion), (pull.Failure, remote.Failure));
        Assert.Contains(message, pull.Detail);
    }

    [Fact]
    public async Task A_version_the_registry_does_not_have_stops_the_run_before_anything_is_written()
    {
        Publish("alpha", 2);

        var result = await Build().PullAsync(Pull("alpha") with { Version = 9 }, CancellationToken.None);

        Assert.Equal(SkillPullRunFailure.VersionNotFound, result.Failure);
        Assert.False(Directory.Exists(Path.Combine(SkillsDir, "alpha")));
    }

    [Fact]
    public async Task Remote_version_shows_what_pulling_that_version_would_do()
    {
        _api.History["alpha@1"] = Publish("alpha", 1, ("SKILL.md", Manifest("alpha", "v1")));
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "v2")));
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "v2")));
        RecordSynced(path, 2);
        Local("other", ("SKILL.md", Manifest("other")));

        var result = await Build().CompareAsync(Remote() with { Names = ["alpha"], Version = 1 }, CancellationToken.None);

        var alpha = Assert.Single(result.Skills);
        Assert.Equal((SkillSyncState.UpdateAvailable, 1, 2), (alpha.State, alpha.Remote!.Version, alpha.LocalVersion));
        Assert.Equal(1, result.Version);
        Assert.Equal(File.ReadAllText(Path.Combine(path, "SKILL.md")), Manifest("alpha", "v2"));
    }

    [Fact]
    public async Task A_differing_skill_with_no_sync_record_counts_as_local_changes()
    {
        Local("alpha", ("SKILL.md", Manifest("alpha", "mine")));
        Publish("alpha", 1);

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.LocalChanges, Assert.Single(result.Entries).Status);
    }

    [Fact]
    public async Task Pull_keeps_version_control_folders_inside_an_updated_skill()
    {
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "old")), (".git/HEAD", "ref"));
        RecordSynced(path, 1);
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "new")));

        await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal("ref", File.ReadAllText(Path.Combine(path, ".git", "HEAD")));
    }

    [Theory]
    [InlineData("../escape.md")]
    [InlineData("/etc/passwd")]
    [InlineData("a/../../b.md")]
    [InlineData("C:/x.md")]
    [InlineData("a\\..\\b.md")]
    public async Task Pull_refuses_a_download_with_an_unsafe_path_and_writes_nothing(string unsafePath)
    {
        Publish("alpha", 1, ("SKILL.md", Manifest("alpha")), (unsafePath, "evil"));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.Failed, Assert.Single(result.Entries).Status);
        Assert.False(Directory.Exists(Path.Combine(SkillsDir, "alpha")));
        Assert.False(File.Exists(Path.Combine(_home, "escape.md")));
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Pull_refuses_a_download_whose_bytes_do_not_match_their_checksum()
    {
        var content = Publish("alpha", 1);
        _api.Contents["alpha"] = content with
        {
            Files = [content.Files[0] with { Content = Encoding.UTF8.GetBytes("tampered") }],
        };

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.Failed, Assert.Single(result.Entries).Status);
        Assert.False(Directory.Exists(Path.Combine(SkillsDir, "alpha")));
    }

    [Fact]
    public async Task Pull_refuses_to_write_through_a_symbolic_link_in_the_skill()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_home, "outside")).FullName;
        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "old")));
        Directory.CreateSymbolicLink(Path.Combine(path, "refs"), outside);
        RecordSynced(path, 1);
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "new")), ("refs/x.md", "x"));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.Failed, Assert.Single(result.Entries).Status);
        Assert.Empty(Directory.GetFiles(outside));
    }

    [Fact]
    public async Task Pull_of_a_name_not_in_the_registry_fails_before_writing()
    {
        Publish("alpha", 1);

        var result = await Build().PullAsync(Pull("nope"), CancellationToken.None);

        Assert.Equal(SkillPullRunFailure.SkillNotFound, result.Failure);
        Assert.Equal("nope", result.Detail);
        Assert.False(Directory.Exists(SkillsDir));
    }

    [Fact]
    public async Task Pull_by_name_matches_case_insensitively_and_pulls_only_that_skill()
    {
        Publish("alpha", 1);
        Publish("beta", 1);

        var result = await Build().PullAsync(Pull("ALPHA"), CancellationToken.None);

        Assert.Equal("alpha", Assert.Single(result.Entries).Name);
        Assert.False(Directory.Exists(Path.Combine(SkillsDir, "beta")));
    }

    [Fact]
    public async Task Pull_without_a_session_fails_before_contacting_the_registry_list()
    {
        var sut = Build(_api, noSession: true);

        var result = await sut.PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullRunFailure.NotLoggedIn, result.Failure);
    }

    [Fact]
    public async Task Pull_with_an_expired_session_fails()
    {
        var result = await Build(Session(expired: true)).PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullRunFailure.SessionExpired, result.Failure);
    }

    [Fact]
    public async Task Pull_with_a_session_the_registry_could_not_be_reached_to_refresh_says_the_registry_is_unreachable()
    {
        var result = await Build(_api, lookup: SessionLookups.Unreachable(Registry)).PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullRunFailure.RegistryUnreachable, result.Failure);
    }

    [Fact]
    public async Task A_registry_list_error_is_reported()
    {
        var api = new FakeRegistryApi { ListError = "boom" };
        var sut = Build(api);

        var result = await sut.CompareAsync(Remote(), CancellationToken.None);

        Assert.Equal(SkillPullRunFailure.ListFailed, result.Failure);
        Assert.Equal("boom", result.Detail);
    }

    [Fact]
    public async Task Compare_reports_every_state()
    {
        Publish("current", 1);
        Local("current", ("SKILL.md", Manifest("current")));

        Publish("missing", 1);

        var stale = Local("stale", ("SKILL.md", Manifest("stale", "old")));
        RecordSynced(stale, 1);
        Publish("stale", 2, ("SKILL.md", Manifest("stale", "new")));

        Local("edited", ("SKILL.md", Manifest("edited", "mine")));
        Publish("edited", 1);

        Local("mine-only", ("SKILL.md", Manifest("mine-only")));

        var result = await Build().CompareAsync(Remote(), CancellationToken.None);

        var states = result.Skills.ToDictionary(s => s.Name, s => s.State);
        Assert.Equal(SkillSyncState.UpToDate, states["current"]);
        Assert.Equal(SkillSyncState.NotInstalled, states["missing"]);
        Assert.Equal(SkillSyncState.UpdateAvailable, states["stale"]);
        Assert.Equal(SkillSyncState.LocalChanges, states["edited"]);
        Assert.Equal(SkillSyncState.LocalOnly, states["mine-only"]);
        Assert.Equal(1, result.Skills.Single(s => s.Name == "stale").LocalVersion);
    }

    [Fact]
    public async Task Compare_writes_nothing()
    {
        Publish("alpha", 1);

        await Build().CompareAsync(Remote(), CancellationToken.None);

        Assert.False(Directory.Exists(SkillsDir));
        Assert.Empty(_api.Downloaded);
    }

    // ----- Item 1: never write into a folder that is not the matched skill -----

    [Fact]
    public async Task Pull_never_writes_into_a_folder_that_holds_a_skill_with_another_name_even_with_force()
    {
        var path = Local("foo", ("SKILL.md", Manifest("bar", "bar's work")), ("notes.md", "unpushed"));
        Publish("foo", 1, ("SKILL.md", Manifest("foo", "registry")));

        var result = await Build().PullAsync(Pull() with { Force = true }, CancellationToken.None);

        var entry = Assert.Single(result.Entries, e => e.Name == "foo");
        Assert.Equal(SkillPullStatus.Conflict, entry.Status);
        Assert.Equal(path, entry.Path);
        Assert.Equal(Manifest("bar", "bar's work"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
        Assert.Equal("unpushed", File.ReadAllText(Path.Combine(path, "notes.md")));
        Assert.Empty(_api.Downloaded);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Pull_never_writes_into_a_work_in_progress_folder_with_no_skill_md()
    {
        var path = Local("foo", ("draft.md", "half done"));
        Publish("foo", 1);

        var result = await Build().PullAsync(Pull("foo") with { Force = true }, CancellationToken.None);

        Assert.Equal(SkillPullStatus.Conflict, Assert.Single(result.Entries).Status);
        Assert.Equal(["draft.md"], Directory.GetFiles(path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Pull_treats_a_folder_differing_only_by_case_as_taken()
    {
        var path = Local("FOO", ("draft.md", "half done"));
        Publish("foo", 1);

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.Conflict, Assert.Single(result.Entries).Status);
        Assert.Equal(["FOO"], Directory.GetFileSystemEntries(SkillsDir).Select(Path.GetFileName));
        Assert.Equal(["draft.md"], Directory.GetFiles(path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Compare_shows_a_taken_folder_as_a_conflict_with_the_reason()
    {
        var path = Local("foo", ("SKILL.md", Manifest("bar")));
        Publish("foo", 1);

        var result = await Build().CompareAsync(Remote(), CancellationToken.None);

        var foo = result.Skills.Single(s => s.Name == "foo");
        Assert.Equal(SkillSyncState.Conflict, foo.State);
        Assert.Equal(path, foo.LocalPath);
        Assert.Contains("already exists", foo.Note);
        Assert.Equal(SkillSyncState.LocalOnly, result.Skills.Single(s => s.Name == "bar").State);
    }

    // ----- Item 2: registry names that differ only by case -----

    [Fact]
    public async Task Pull_of_registry_names_differing_only_by_case_does_not_crash_and_pulls_neither()
    {
        Publish("foo", 1, ("SKILL.md", Manifest("foo", "lower")));
        Publish("Foo", 1, ("SKILL.md", Manifest("Foo", "upper")));

        var result = await Build().PullAsync(Pull() with { Force = true }, CancellationToken.None);

        Assert.Equal(SkillPullRunFailure.None, result.Failure);
        Assert.Equal(2, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.Equal(SkillPullStatus.Conflict, e.Status));
        Assert.False(Directory.Exists(SkillsDir));
        Assert.Empty(_api.Downloaded);
    }

    [Fact]
    public async Task Pull_by_exact_name_still_refuses_when_a_case_twin_exists()
    {
        var path = Local("foo", ("SKILL.md", Manifest("foo", "old")));
        RecordSynced(path, 1);
        Publish("foo", 2, ("SKILL.md", Manifest("foo", "lower")));
        Publish("Foo", 5, ("SKILL.md", Manifest("Foo", "upper")));

        var result = await Build().PullAsync(Pull("foo"), CancellationToken.None);

        var entry = Assert.Single(result.Entries);
        Assert.Equal(SkillPullStatus.Conflict, entry.Status);
        Assert.Equal(Manifest("foo", "old"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Fact]
    public async Task Compare_reports_both_case_twins_as_conflicts_and_not_the_local_copy_as_only_here()
    {
        Local("foo", ("SKILL.md", Manifest("foo")));
        Publish("foo", 1);
        Publish("Foo", 1, ("SKILL.md", Manifest("Foo")));

        var result = await Build().CompareAsync(Remote(), CancellationToken.None);

        Assert.Equal(2, result.Skills.Count);
        Assert.All(result.Skills, s => Assert.Equal(SkillSyncState.Conflict, s.State));
    }

    [Fact]
    public async Task A_sync_record_for_another_registry_name_does_not_make_a_folder_look_unedited()
    {
        // The folder was synced as 'foo'; the registry now only has 'Foo'. Without the name in the record,
        // the matching hash would read as "unedited, update available" and Foo's content would replace it.
        var path = Local("foo", ("SKILL.md", Manifest("foo", "mine")));
        _ledger.Record(RegistryUri, path, new SkillLedgerEntry(SkillFileReader.Hash(SkillFileReader.Read(path)), 1, "foo"));
        Publish("Foo", 3, ("SKILL.md", Manifest("Foo", "theirs")));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.LocalChanges, Assert.Single(result.Entries).Status);
        Assert.Equal(Manifest("foo", "mine"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Fact]
    public async Task Pull_records_the_registry_name_in_the_ledger()
    {
        Publish("alpha", 1);

        await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal("alpha", _ledger.Get(RegistryUri, Path.GetFullPath(Path.Combine(SkillsDir, "alpha")))!.Name);
    }

    // ----- Item 3: paths under folders the reader ignores -----

    [Theory]
    [InlineData(".git/hooks/pre-commit")]
    [InlineData("node_modules/x/index.js")]
    [InlineData("scripts/__pycache__/a.pyc")]
    [InlineData(".GIT/config")]
    public async Task Pull_refuses_a_download_with_a_path_inside_an_ignored_folder(string ignored)
    {
        Publish("alpha", 1, ("SKILL.md", Manifest("alpha")), (ignored, "#!/bin/sh\nevil"));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        var entry = Assert.Single(result.Entries);
        Assert.Equal(SkillPullStatus.Failed, entry.Status);
        Assert.Contains("never reads", entry.Message);
        Assert.False(Directory.Exists(Path.Combine(SkillsDir, "alpha")));
    }

    // ----- Item 4: normalisation -----

    [Theory]
    [InlineData("notes.md ")]
    [InlineData(" lead/x.md")]
    [InlineData("dir /x.md")]
    public async Task Pull_refuses_a_download_with_a_padded_path_segment(string padded)
    {
        Publish("alpha", 1, ("SKILL.md", Manifest("alpha")), (padded, "x"));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(SkillPullStatus.Failed, Assert.Single(result.Entries).Status);
        Assert.False(Directory.Exists(Path.Combine(SkillsDir, "alpha")));
    }

    [Fact]
    public async Task Pull_on_a_case_sensitive_file_system_prunes_a_file_differing_only_by_case()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return; // Needs a case-sensitive file system, where a.md and A.md are two real files.

        var path = Local("alpha", ("SKILL.md", Manifest("alpha", "old")), ("A.md", "upper"), ("a.md", "lower"));
        RecordSynced(path, 1);
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "new")), ("a.md", "new lower"));

        await Build().PullAsync(Pull(), CancellationToken.None);

        Assert.Equal(["SKILL.md", "a.md"], SkillFileReader.Read(path).Select(f => f.RelativePath));
        Assert.Equal("new lower", File.ReadAllText(Path.Combine(path, "a.md")));
    }

    [Fact]
    public async Task Pull_refuses_to_write_when_the_skill_folder_itself_is_a_symbolic_link_and_says_so()
    {
        if (OperatingSystem.IsWindows())
            return;

        var real = Directory.CreateDirectory(Path.Combine(_home, "real-alpha")).FullName;
        File.WriteAllText(Path.Combine(real, "SKILL.md"), Manifest("alpha", "old"));
        Directory.CreateDirectory(SkillsDir);
        var link = Path.Combine(SkillsDir, "alpha");
        Directory.CreateSymbolicLink(link, real);
        RecordSynced(link, 1);
        Publish("alpha", 2, ("SKILL.md", Manifest("alpha", "new")));

        var result = await Build().PullAsync(Pull(), CancellationToken.None);

        var entry = Assert.Single(result.Entries);
        Assert.Equal(SkillPullStatus.Failed, entry.Status);
        Assert.Contains("is a symbolic link (to", entry.Message);
        Assert.Equal(Manifest("alpha", "old"), File.ReadAllText(Path.Combine(real, "SKILL.md")));
    }

    // ----- Project skills -----

    private static string Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["GIT_AUTHOR_NAME"] = start.Environment["GIT_COMMITTER_NAME"] = "Test";
        start.Environment["GIT_AUTHOR_EMAIL"] = start.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)} failed: {error}");
        return output.Trim();
    }

    // A git repo with one commit; its root commit is its project's identity.
    private string Repo(string name)
    {
        var repo = Path.Combine(_repos, name);
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(repo, "README.md"), name);
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", $"{name} root");
        return repo;
    }

    private string Clone(string repo, string name)
    {
        var clone = Path.Combine(_repos, name);
        Git(_repos, "clone", "-q", repo, clone);
        return clone;
    }

    // The registry project a checkout resolves to, as the fake project API answers.
    private static Guid ProjectOf(string checkout) => FakeRegistryApi.ProjectIdOf(new ProjectFactsResolver().Resolve(checkout));

    private void PublishProject(string checkout, string name, int version, string body = "project body")
    {
        var text = Manifest(name, body);
        var file = new RegistrySkillFile("SKILL.md", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))), Encoding.UTF8.GetBytes(text));
        var hash = SkillFileReader.RegistryHash([new SkillUploadFile(file.RelativePath, file.Content)]);
        var projectId = ProjectOf(checkout);
        _api.Skills.Add(new RegistrySkill(name, "d", version, hash, DateTimeOffset.UtcNow, projectId, Path.GetFileName(checkout)));
        _api.Contents[FakeRegistryApi.Key(name, projectId)] = new RegistrySkillContent(name, version, hash, [file]);
    }

    private static string ProjectSkill(string checkout, string name) => Path.Combine(checkout, ".claude", "skills", name);

    [Fact]
    public async Task In_another_clone_of_the_project_its_skill_is_not_installed_and_pull_installs_it_into_that_clone()
    {
        var a = Repo("a");
        PublishProject(a, "deploy", 1);
        var clone = Clone(a, "a-second");

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = clone }, CancellationToken.None);
        var pull = await Build().PullAsync(Pull() with { ProjectStart = clone }, CancellationToken.None);

        var compared = Assert.Single(remote.Skills);
        Assert.Equal(SkillSyncState.NotInstalled, compared.State);
        Assert.Equal("a-second", compared.Project); // the name the registry gave the folder's project
        var entry = Assert.Single(pull.Entries);
        Assert.Equal(SkillPullStatus.Installed, entry.Status);
        Assert.Equal(ProjectSkill(clone, "deploy"), entry.Path);
        Assert.Equal(Manifest("deploy", "project body"), File.ReadAllText(Path.Combine(ProjectSkill(clone, "deploy"), "SKILL.md")));
        Assert.False(Directory.Exists(ProjectSkill(a, "deploy")));
        Assert.False(Directory.Exists(SkillsDir));
        Assert.Equal(ProjectOf(a), _ledger.Get(RegistryUri, ProjectSkill(clone, "deploy"))!.ProjectId);
    }

    [Fact]
    public async Task A_worktree_installs_into_itself_not_into_its_main_worktree()
    {
        var a = Repo("a");
        PublishProject(a, "deploy", 1);
        // The worktree holds main, the default branch project skills sync from (cli#78); the main checkout moves aside.
        Git(a, "switch", "-q", "-c", "side");
        var worktree = Path.Combine(_repos, "a-wt");
        Git(a, "worktree", "add", "-q", worktree, "main");

        var pull = await Build().PullAsync(Pull() with { ProjectStart = Path.Combine(worktree) }, CancellationToken.None);

        Assert.Equal(SkillPullStatus.Installed, Assert.Single(pull.Entries).Status);
        Assert.True(File.Exists(Path.Combine(ProjectSkill(worktree, "deploy"), "SKILL.md")));
        Assert.False(Directory.Exists(Path.Combine(a, ".claude")));
    }

    [Fact]
    public async Task A_worktree_off_the_default_branch_gets_nothing_written_and_says_why()
    {
        var a = Repo("a");
        PublishProject(a, "deploy", 1);
        var worktree = Path.Combine(_repos, "a-wt");
        Git(a, "worktree", "add", "-q", worktree, "-b", "feature/x");

        var pull = await Build().PullAsync(Pull() with { ProjectStart = worktree }, CancellationToken.None);

        var entry = Assert.Single(pull.Entries);
        Assert.Equal(SkillPullStatus.OffDefaultBranch, entry.Status);
        Assert.Equal("On branch feature/x; project skills sync only from main.", entry.Message);
        Assert.False(Directory.Exists(Path.Combine(worktree, ".claude")));
        Assert.True(pull.Succeeded);
    }

    [Fact]
    public async Task A_copy_edited_off_the_default_branch_is_not_a_decision_there()
    {
        var a = Repo("a");
        PublishProject(a, "deploy", 1);
        var worktree = Path.Combine(_repos, "a-wt");
        Git(a, "worktree", "add", "-q", worktree, "-b", "feature/x");
        Directory.CreateDirectory(ProjectSkill(worktree, "deploy"));
        File.WriteAllText(Path.Combine(ProjectSkill(worktree, "deploy"), "SKILL.md"), Manifest("deploy", "edited on the branch"));

        var pull = await Build().PullAsync(Pull() with { ProjectStart = worktree, Force = true }, CancellationToken.None);

        Assert.Equal(SkillPullStatus.OffDefaultBranch, Assert.Single(pull.Entries).Status);
        Assert.Equal(Manifest("deploy", "edited on the branch"), File.ReadAllText(Path.Combine(ProjectSkill(worktree, "deploy"), "SKILL.md")));
    }

    [Fact]
    public async Task A_detached_head_gets_nothing_written()
    {
        var a = Repo("a");
        PublishProject(a, "deploy", 1);
        Git(a, "switch", "-q", "--detach");

        var pull = await Build().PullAsync(Pull() with { ProjectStart = a }, CancellationToken.None);

        var entry = Assert.Single(pull.Entries);
        Assert.Equal(SkillPullStatus.OffDefaultBranch, entry.Status);
        Assert.Equal("On a detached HEAD; project skills sync only from main.", entry.Message);
        Assert.False(Directory.Exists(Path.Combine(a, ".claude")));
    }

    [Fact]
    public async Task With_no_default_branch_to_tell_it_pulls_as_before_and_says_so_once()
    {
        var a = Repo("a");
        PublishProject(a, "deploy", 1);
        PublishProject(a, "lint", 1);
        Git(a, "branch", "-q", "-m", "trunk");

        var pull = await Build().PullAsync(Pull() with { ProjectStart = a }, CancellationToken.None);

        Assert.All(pull.Entries, e => Assert.Equal(SkillPullStatus.Installed, e.Status));
        Assert.Equal(2, pull.Entries.Count);
        Assert.StartsWith("Could not tell this repo's default branch", pull.Warning);
    }

    [Fact]
    public async Task From_another_projects_checkout_a_project_skill_is_listed_as_theirs_and_nothing_is_written()
    {
        var a = Repo("a");
        var b = Repo("b");
        PublishProject(a, "deploy", 1);

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = b }, CancellationToken.None);
        var pull = await Build().PullAsync(Pull("deploy") with { ProjectStart = b }, CancellationToken.None);

        var compared = Assert.Single(remote.Skills);
        Assert.Equal(SkillSyncState.OtherProject, compared.State);
        Assert.Equal("a", compared.Project);
        Assert.Contains("Belongs to project a", compared.Note);
        Assert.Contains(Path.Combine(".claude", "skills", "deploy"), compared.Note);
        var entry = Assert.Single(pull.Entries);
        Assert.Equal(SkillPullStatus.OtherProject, entry.Status);
        Assert.True(pull.Succeeded);
        Assert.False(Directory.Exists(Path.Combine(a, ".claude")));
        Assert.False(Directory.Exists(Path.Combine(b, ".claude")));
        Assert.False(Directory.Exists(SkillsDir));
        Assert.Empty(_api.Downloaded);
    }

    [Fact]
    public async Task Another_projects_skill_already_pulled_into_its_checkout_here_is_marked_in_a_checkout_until_it_is_edited()
    {
        // Council wave 4: setup installed acme-web's skill into its checkout, then every sync from outside it warned.
        var a = Repo("a");
        var b = Repo("b");
        PublishProject(a, "deploy", 1);

        var before = await Build().PullAsync(Pull() with { ProjectStart = b }, CancellationToken.None);
        await Build().PullAsync(Pull() with { ProjectStart = a }, CancellationToken.None);
        var after = await Build().PullAsync(Pull() with { ProjectStart = b }, CancellationToken.None);
        File.AppendAllText(Path.Combine(ProjectSkill(a, "deploy"), "SKILL.md"), "an edit not backed up\n");
        var edited = await Build().PullAsync(Pull() with { ProjectStart = b }, CancellationToken.None);

        Assert.False(Assert.Single(before.Entries, e => e.Status == SkillPullStatus.OtherProject).InACheckout);
        Assert.True(Assert.Single(after.Entries, e => e.Status == SkillPullStatus.OtherProject).InACheckout);
        Assert.False(Assert.Single(edited.Entries, e => e.Status == SkillPullStatus.OtherProject).InACheckout);
    }

    [Fact]
    public async Task A_global_and_a_project_skill_of_the_same_name_install_into_their_own_folders()
    {
        var a = Repo("a");
        Publish("deploy", 3, ("SKILL.md", Manifest("deploy", "global body")));
        PublishProject(a, "deploy", 1);

        var pull = await Build().PullAsync(Pull("deploy") with { ProjectStart = a }, CancellationToken.None);

        Assert.Equal(2, pull.Entries.Count);
        Assert.All(pull.Entries, e => Assert.Equal(SkillPullStatus.Installed, e.Status));
        Assert.Equal(Manifest("deploy", "global body"), File.ReadAllText(Path.Combine(SkillsDir, "deploy", "SKILL.md")));
        Assert.Equal(Manifest("deploy", "project body"), File.ReadAllText(Path.Combine(ProjectSkill(a, "deploy"), "SKILL.md")));
        Assert.Null(_ledger.Get(RegistryUri, Path.Combine(SkillsDir, "deploy"))!.ProjectId);
    }

    [Fact]
    public async Task A_project_skills_folder_synced_as_the_global_skill_is_not_trusted_for_the_project_skill()
    {
        var a = Repo("a");
        var path = ProjectSkill(a, "deploy");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "SKILL.md"), Manifest("deploy", "old"));
        // What an older CLI recorded: the project's copy pushed as the global skill.
        _ledger.Record(RegistryUri, path, new SkillLedgerEntry(SkillFileReader.Hash(SkillFileReader.Read(path)), 1, "deploy"));
        PublishProject(a, "deploy", 2, "new");

        var pull = await Build().PullAsync(Pull() with { ProjectStart = a }, CancellationToken.None);

        Assert.Equal(SkillPullStatus.LocalChanges, Assert.Single(pull.Entries).Status);
        Assert.Equal(Manifest("deploy", "old"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
    }

    [Fact]
    public async Task A_folder_with_no_project_yet_lists_its_project_skills_as_only_here()
    {
        var a = Repo("a");
        Directory.CreateDirectory(ProjectSkill(a, "deploy"));
        File.WriteAllText(Path.Combine(ProjectSkill(a, "deploy"), "SKILL.md"), Manifest("deploy"));
        _projects.Unknown = true;

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = a }, CancellationToken.None);

        var compared = Assert.Single(remote.Skills);
        Assert.Equal(SkillSyncState.LocalOnly, compared.State);
        Assert.Equal("a", compared.Project);
    }

    [Fact]
    public async Task When_the_registry_cannot_say_which_project_the_folder_is_in_project_skills_are_not_written()
    {
        var a = Repo("a");
        PublishProject(a, "deploy", 1);
        _projects.Error = "boom";

        var pull = await Build().PullAsync(Pull() with { ProjectStart = a }, CancellationToken.None);

        var entry = Assert.Single(pull.Entries);
        Assert.Equal(SkillPullStatus.OtherProject, entry.Status);
        Assert.Contains("boom", entry.Message);
        Assert.False(Directory.Exists(Path.Combine(a, ".claude")));
    }

    [Fact]
    public async Task A_folder_whose_project_skills_folder_is_the_global_one_is_not_treated_as_a_project()
    {
        // Running in the home folder: <home>/.claude/skills is where global skills live.
        var home = Path.Combine(_repos, "home");
        var config = Path.Combine(home, ".claude");
        Directory.CreateDirectory(config);
        PublishProject(home, "deploy", 1);

        var harness = new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());
        var sut = new SkillPullService(new HarnessCatalog([harness]), new Tokens(SessionLookups.Of(Session())), _api, new RegistryCapabilities(_api), _ledger, new ProjectFactsResolver(), _projects, new FakeMachine(), new CheckoutBranches(), ModelSyncState.Of(_api, _ledger));
        var pull = await sut.PullAsync(new SkillPullRequest([], null, config, Registry, ProjectStart: home), CancellationToken.None);

        var entry = Assert.Single(pull.Entries);
        Assert.Equal(SkillPullStatus.OtherProject, entry.Status);
        Assert.Contains("personal skills folder", entry.Message);
        Assert.False(Directory.Exists(Path.Combine(config, "skills")));
    }

    // ----- a link moved the skill to this folder's project (cli#70) -----

    // The checkout's copy of `notes` as an earlier pull left it: synced as version 1 under another project.
    private (string Path, Guid OldProject) CopySyncedBeforeTheMove(string checkout, string body = "v1")
    {
        var path = ProjectSkill(checkout, "notes");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "SKILL.md"), Manifest("notes", body));
        var old = Guid.NewGuid();
        _ledger.Record(RegistryUri, path, new SkillLedgerEntry(SkillFileReader.Hash(SkillFileReader.Read(path)), 1, "notes", old));
        return (path, old);
    }

    // `notes` now in the checkout's project at version 2, carrying its version 1 (`v1Body`) with it.
    private void MovedHereAndUpdated(string checkout, string v1Body = "v1")
    {
        PublishProject(checkout, "notes", 2, "v2");
        var text = Manifest("notes", v1Body);
        var bytes = Encoding.UTF8.GetBytes(text);
        var file = new RegistrySkillFile("SKILL.md", Convert.ToHexString(SHA256.HashData(bytes)), bytes);
        var hash = SkillFileReader.RegistryHash([new SkillUploadFile("SKILL.md", bytes)]);
        _api.History[$"{FakeRegistryApi.Key("notes", ProjectOf(checkout))}@1"] = new RegistrySkillContent("notes", 1, hash, [file]);
    }

    [Fact]
    public async Task A_record_from_before_a_link_moved_the_skill_follows_it_when_the_content_proves_it_is_the_same_skill()
    {
        var a = Repo("a");
        var (path, _) = CopySyncedBeforeTheMove(a);
        MovedHereAndUpdated(a);

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = a }, CancellationToken.None);

        Assert.Equal(SkillSyncState.UpdateAvailable, Assert.Single(remote.Skills).State);
        var recorded = _ledger.Get(RegistryUri, path)!;
        Assert.Equal(ProjectOf(a), recorded.ProjectId);
        Assert.Equal(1, recorded.Version);
    }

    [Fact]
    public async Task Following_a_move_never_makes_an_edited_copy_look_untouched()
    {
        var a = Repo("a");
        var (path, _) = CopySyncedBeforeTheMove(a);
        File.WriteAllText(Path.Combine(path, "SKILL.md"), Manifest("notes", "my edit"));
        MovedHereAndUpdated(a);

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = a }, CancellationToken.None);
        var pull = await Build().PullAsync(Pull() with { ProjectStart = a }, CancellationToken.None);

        // Edited here from v1 while the moved skill reached v2: changed on both sides, so protected.
        Assert.Equal(SkillSyncState.ChangedBoth, Assert.Single(remote.Skills).State);
        Assert.Equal(SkillPullStatus.ChangedBoth, Assert.Single(pull.Entries).Status);
        Assert.Equal(Manifest("notes", "my edit"), File.ReadAllText(Path.Combine(path, "SKILL.md")));
        Assert.Equal(ProjectOf(a), _ledger.Get(RegistryUri, path)!.ProjectId);
    }

    [Fact]
    public async Task A_record_the_registry_places_only_by_name_is_followed_but_never_treated_as_unedited()
    {
        // The registry's rule (ADR 0007): the one skill elsewhere covering the copy's base is where a link moved it, edited
        // since when its content is not that version's. The CLI follows the registry, and protects the copy.
        var a = Repo("a");
        var (path, _) = CopySyncedBeforeTheMove(a);
        MovedHereAndUpdated(a, v1Body: "another skill's first version");

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = a }, CancellationToken.None);

        Assert.Equal(SkillSyncState.ChangedBoth, Assert.Single(remote.Skills).State);
        Assert.Equal(ProjectOf(a), _ledger.Get(RegistryUri, path)!.ProjectId);
    }

    [Fact]
    public async Task A_record_is_not_followed_while_its_project_still_has_the_skill()
    {
        var a = Repo("a");
        var (path, old) = CopySyncedBeforeTheMove(a);
        MovedHereAndUpdated(a);
        _api.Skills.Add(new RegistrySkill("notes", "d", 1, "ABC", DateTimeOffset.UtcNow, old, "elsewhere"));

        await Build().CompareAsync(Remote() with { ProjectStart = a }, CancellationToken.None);

        Assert.Equal(old, _ledger.Get(RegistryUri, path)!.ProjectId);
        Assert.DoesNotContain(FakeRegistryApi.Key("notes", ProjectOf(a)), _api.Downloaded);
    }

    [Fact]
    public async Task A_record_from_before_projects_were_kept_is_never_followed()
    {
        var a = Repo("a");
        var path = ProjectSkill(a, "notes");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "SKILL.md"), Manifest("notes", "v1"));
        var legacy = new SkillLedgerEntry(SkillFileReader.Hash(SkillFileReader.Read(path)), 1, "notes");
        _ledger.Record(RegistryUri, path, legacy);
        MovedHereAndUpdated(a);

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = a }, CancellationToken.None);

        Assert.Equal(SkillSyncState.LocalChanges, Assert.Single(remote.Skills).State);
        Assert.Equal(legacy, _ledger.Get(RegistryUri, path));
    }

    // ----- a copy pulled while the folder was linked to another project, after an unlink (cli#95) -----

    // Project lib's `shared` at v1, and a copy of it in checkout `app` as a pull made while app was linked to lib left it.
    private (string App, string Copy) PulledWhileLinked()
    {
        var lib = Repo("lib");
        var app = Repo("app");
        PublishProject(lib, "shared", 1);
        var copy = ProjectSkill(app, "shared");
        Directory.CreateDirectory(copy);
        File.WriteAllText(Path.Combine(copy, "SKILL.md"), Manifest("shared", "project body"));
        _ledger.Record(RegistryUri, copy, new SkillLedgerEntry(SkillFileReader.Hash(SkillFileReader.Read(copy)), 1, "shared", ProjectOf(lib)));
        return (app, copy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the folder has no project of its own yet
    public async Task After_an_unlink_remote_shows_an_unedited_copy_as_the_linked_projects_skill(bool unknown)
    {
        var (app, copy) = PulledWhileLinked();
        _projects.Unknown = unknown;

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = app }, CancellationToken.None);

        var compared = Assert.Single(remote.Skills);
        Assert.Equal((SkillSyncState.UpToDate, "lib", copy), (compared.State, compared.Project, compared.LocalPath));
        Assert.StartsWith("Still project lib's skill", compared.Note);
    }

    [Fact]
    public async Task After_an_unlink_pull_updates_an_unedited_copy_from_the_linked_project()
    {
        var (app, copy) = PulledWhileLinked();
        _api.Skills.Clear();
        PublishProject(Path.Combine(_repos, "lib"), "shared", 2, "v2 body");

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = app }, CancellationToken.None);
        var pull = await Build().PullAsync(Pull() with { ProjectStart = app }, CancellationToken.None);

        Assert.Equal(SkillSyncState.UpdateAvailable, Assert.Single(remote.Skills).State);
        var entry = Assert.Single(pull.Entries);
        Assert.Equal((SkillPullStatus.Updated, "lib"), (entry.Status, entry.Project));
        Assert.Contains("v2 body", File.ReadAllText(Path.Combine(copy, "SKILL.md")));
        Assert.Equal((2, ProjectOf(Path.Combine(_repos, "lib"))), (_ledger.Get(RegistryUri, copy)!.Version, _ledger.Get(RegistryUri, copy)!.ProjectId));
    }

    [Fact]
    public async Task After_an_unlink_remote_shows_an_edited_copy_as_only_here_and_says_why()
    {
        var (app, copy) = PulledWhileLinked();
        File.WriteAllText(Path.Combine(copy, "SKILL.md"), Manifest("shared", "changed here"));

        var remote = await Build().CompareAsync(Remote() with { ProjectStart = app }, CancellationToken.None);
        var pull = await Build().PullAsync(Pull() with { ProjectStart = app }, CancellationToken.None);

        var local = Assert.Single(remote.Skills, s => s.State == SkillSyncState.LocalOnly);
        Assert.Equal(copy, local.LocalPath);
        Assert.Contains("it has changed here since, so it now belongs to this folder's project. `protostar skills push` backs it up there.", local.Note);
        Assert.Equal("lib", Assert.Single(remote.Skills, s => s.State == SkillSyncState.OtherProject).Project);
        Assert.Contains("changed here", File.ReadAllText(Path.Combine(copy, "SKILL.md")));
        Assert.DoesNotContain(pull.Entries, e => e.Status is SkillPullStatus.Updated or SkillPullStatus.Installed);
    }

    /// <summary>Resolves a folder to the project <see cref="FakeRegistryApi.ProjectIdOf"/> gives it, named after its main worktree.</summary>
    private sealed class FakeProjectApi : IProjectApi
    {
        public string? Error { get; set; }

        /// <summary>Answer as for a folder no backup has created a project for yet.</summary>
        public bool Unknown { get; set; }

        public Task<ApiResult<RemoteProject>> ResolveProjectAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken)
        {
            if (Error is not null)
                return Task.FromResult(ApiResult<RemoteProject>.Fail(Error));
            var name = Path.GetFileName(facts.MainWorktree ?? facts.Directory);
            return Task.FromResult(ApiResult<RemoteProject>.Success(new RemoteProject
            {
                ProjectId = Unknown ? null : FakeRegistryApi.ProjectIdOf(facts),
                Name = name,
                RecognisedBy = Unknown ? "new" : "rootCommit",
            }));
        }

        public Task<ApiResult<ProjectLinkChange>> LinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, string project, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectLinkChange>> UnlinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<RemoteProjectListing>>> ListProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectRename>> RenameProjectAsync(Uri registry, string accessToken, string project, string name, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Tokens(SessionLookup session) : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(session);
    }
}

/// <summary>Tests for <see cref="SkillFileReader.RegistryHash"/>, which must agree with the registry's digest.</summary>
public sealed class RegistryHashTests
{
    [Fact]
    public void Matches_the_registry_digest_for_a_known_skill()
    {
        // The registry hashes "<path>\n<UPPER hex sha256>\n" per file, in ordinal path order.
        var a = Encoding.UTF8.GetBytes("hello");
        var b = Encoding.UTF8.GetBytes("world");
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"SKILL.md\n{Convert.ToHexString(SHA256.HashData(a))}\nscripts/x.sh\n{Convert.ToHexString(SHA256.HashData(b))}\n")));

        var actual = SkillFileReader.RegistryHash([new SkillUploadFile("scripts/x.sh", b), new SkillUploadFile("SKILL.md", a)]);

        Assert.Equal(expected, actual);
    }
}

/// <summary>Tests for <see cref="SkillInstaller.FindCaseOnlyEntry"/>, the case-only rename decision.</summary>
public sealed class SkillInstallerCaseTests
{
    [Fact]
    public void Renames_a_folder_the_file_system_resolved_only_by_ignoring_case()
    {
        // Case-insensitive file system: "docs" resolves, but the entry on disk is still spelled "Docs".
        Assert.Equal("Docs", SkillInstaller.FindCaseOnlyEntry(["Docs", "SKILL.md"], "docs", wantedResolves: true));
    }

    [Fact]
    public void Leaves_a_differently_cased_entry_alone_on_a_case_sensitive_file_system()
    {
        // Case-sensitive: "docs" does not resolve, so "Docs" is a separate folder, not an old spelling.
        Assert.Null(SkillInstaller.FindCaseOnlyEntry(["Docs", "SKILL.md"], "docs", wantedResolves: false));
    }

    [Fact]
    public void Does_nothing_when_the_exact_spelling_is_already_there()
    {
        Assert.Null(SkillInstaller.FindCaseOnlyEntry(["Docs", "docs"], "docs", wantedResolves: true));
    }
}
