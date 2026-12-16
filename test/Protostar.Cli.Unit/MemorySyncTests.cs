using System.Security.Cryptography;
using System.Text;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="IMemorySyncService"/>, over a fixture Claude Code home and an in-memory registry that versions by content.</summary>
[Collection("ProtostarConfigDir")]
public sealed class MemorySyncTests : IDisposable
{
    private const string Registry = "https://registry.test";
    private readonly string _root = Directory.CreateTempSubdirectory("pstar-memory-").FullName;
    private readonly ClaudeCodeHarness _harness = new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());
    private readonly FakeRegistry _registry = new();
    private readonly FakeLedger _ledger = new();
    private readonly FakeProjects _projects = new();
    // The disk is searched from the fixture root only, so a fixture path such as /src/alpha never meets the real disk.
    private readonly CountingSearch _disk;
    // Overrides _token when set.
    private SessionLookup? _session;
    private StoredToken? _token = new() { Registry = Registry, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) };

    private readonly string? _configDir = Environment.GetEnvironmentVariable("PROTOSTAR_CONFIG_DIR");

    // memories edit keeps the file it opens under protostar's own folder.
    public MemorySyncTests()
    {
        Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", Path.Combine(_root, "config"));
        _disk = new CountingSearch(new EncodedDirectorySearch([_root], Directory.EnumerateDirectories));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", _configDir);
        Directory.Delete(_root, recursive: true);
    }

    private IMemorySyncService Sut() => new MemorySyncService(
        new FakeCatalog(_harness), new FakeTokens(() => _session ?? SessionLookups.Of(_token)), new RegistryCapabilities(_registry), _registry, _registry, _ledger, new FakeMachine(), _projects, _registry, _disk);

    private Task<MemoryPushResult> Push(string? sessionPath = null) =>
        Sut().PushAsync(new MemoryPushRequest(Registry, _root, sessionPath), CancellationToken.None);

    private string Folder(string directory) => Path.Combine(_root, "projects", _harness.ProjectFolderName(directory));

    // A project folder for `directory`, holding a session transcript that records `cwd` (none when null). The line is
    // serialised, as Claude Code writes it, so a Windows path's backslashes are escaped and the transcript stays JSON.
    private string Project(string directory, string? cwd)
    {
        var folder = Folder(directory);
        Directory.CreateDirectory(folder);
        if (cwd is not null)
            File.WriteAllText(Path.Combine(folder, Guid.NewGuid() + ".jsonl"), System.Text.Json.JsonSerializer.Serialize(new { type = "user", cwd }) + "\n");
        return folder;
    }

    private static void Memory(string folder, string path, string text)
    {
        var file = Path.Combine(folder, "memory", path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private string Transcript(string folder) => Directory.GetFiles(folder, "*.jsonl").Single();

    [Fact]
    public async Task First_push_uploads_every_memory_file_with_the_facts_of_the_folder_a_transcript_records()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        Memory(alpha, "notes/port.md", "port 1234");
        var beta = Project("/src/beta", "/src/beta");
        Memory(beta, "MEMORY.md", "beta");

        var result = await Push();

        Assert.True(result.Complete);
        Assert.Equal(3, result.Folders.Sum(f => f.Uploaded));
        Assert.Equal(["/src/alpha", "/src/beta"], _registry.Pushes.Select(p => p.Facts.WorkingDirectory).Order());
        Assert.Equal(["MEMORY.md", "notes/port.md"], _registry.Pushes.Single(p => p.Facts.WorkingDirectory == "/src/alpha").Files.Order());
        Assert.Equal("test", result.Machine);
    }

    [Fact]
    public async Task A_registry_that_lists_memory_written_at_is_sent_each_files_modification_time()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        var written = new DateTime(2026, 10, 1, 8, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(alpha, "memory", "MEMORY.md"), written);
        _registry.Capabilities = [RegistryCapability.Memory, RegistryCapability.MemoryWrittenAt];

        await Push();

        Assert.Equal(new DateTimeOffset(written), _registry.SentWrittenAt["MEMORY.md"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_registry_without_memory_written_at_is_sent_no_written_time(bool listsCapabilities)
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        _registry.Capabilities = listsCapabilities ? [RegistryCapability.Memory] : null;

        await Push();

        Assert.Null(_registry.SentWrittenAt["MEMORY.md"]);
    }

    [Fact]
    public async Task A_second_push_with_nothing_changed_makes_no_network_call()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        await Push();
        _registry.Calls = 0;
        _token = null;

        var result = await Push();

        Assert.True(result.Complete);
        Assert.Equal(0, _registry.Calls);
        Assert.Equal(1, Assert.Single(result.Folders).UpToDate);
    }

    [Fact]
    public async Task Only_a_changed_file_is_uploaded_and_becomes_a_new_version()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        Memory(alpha, "port.md", "port 1234");
        await Push();
        _registry.Pushes.Clear();

        Memory(alpha, "port.md", "port 5678 now");
        var result = await Push();

        Assert.Equal(["port.md"], Assert.Single(_registry.Pushes).Files);
        Assert.Equal(1, Assert.Single(result.Folders).Uploaded);
        Assert.Equal(2, _registry.Versions("/src/alpha", "port.md"));
    }

    [Fact]
    public async Task A_file_touched_without_changing_is_not_uploaded()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        await Push();
        _registry.Pushes.Clear();

        File.SetLastWriteTimeUtc(Path.Combine(alpha, "memory", "MEMORY.md"), DateTime.UtcNow.AddMinutes(5));
        var result = await Push();

        Assert.Empty(_registry.Pushes);
        Assert.True(result.Complete);
    }

    [Fact]
    public async Task A_deleted_file_is_sent_as_a_deletion_once()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        Memory(alpha, "old.md", "stale");
        await Push();
        _registry.Pushes.Clear();

        File.Delete(Path.Combine(alpha, "memory", "old.md"));
        var first = await Push();
        var second = await Push();

        Assert.Equal(["old.md"], Assert.Single(_registry.Pushes).Deleted);
        Assert.Equal(1, Assert.Single(first.Folders).Deleted);
        Assert.Equal(0, Assert.Single(second.Folders).Deleted);
        Assert.True(_registry.IsDeleted("/src/alpha", "old.md"));
    }

    [Fact]
    public async Task A_memory_folder_without_a_transcript_is_skipped_by_name_and_nothing_is_guessed()
    {
        var orphan = Project("/src/orphan", cwd: null);
        Memory(orphan, "MEMORY.md", "orphan");

        var result = await Push();

        var skipped = Assert.Single(result.Skipped);
        Assert.Equal(Path.GetFileName(orphan), skipped.Folder);
        Assert.Empty(_registry.Pushes);
        Assert.Empty(_projects.Asked);
    }

    [Fact]
    public async Task Two_memory_folders_of_one_checkout_are_uploaded_once_from_the_folder_named_after_it()
    {
        _projects.Worktree("/src/beta-wt", main: "/src/beta");
        _projects.Worktree("/src/beta", main: "/src/beta");
        var main = Project("/src/beta", "/src/beta");
        Memory(main, "MEMORY.md", "beta");
        var worktree = Project("/src/beta-wt", "/src/beta-wt");
        Memory(worktree, "stray.md", "stray");

        var result = await Push();

        Assert.Equal(["MEMORY.md"], Assert.Single(_registry.Pushes).Files);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal(Path.GetFileName(worktree), skipped.Folder);
        Assert.True(skipped.Shared);
    }

    [Fact]
    public async Task A_memory_folder_with_no_transcript_of_its_own_uses_a_worktree_transcript_whose_checkout_it_is_named_after()
    {
        _projects.Worktree("/src/beta-wt", main: "/src/beta");
        var main = Project("/src/beta", cwd: null);
        Memory(main, "MEMORY.md", "beta");
        Project("/src/beta-wt", "/src/beta-wt");

        var result = await Push();

        Assert.Empty(result.Skipped);
        Assert.Equal("/src/beta-wt", Assert.Single(_registry.Pushes).Facts.WorkingDirectory);
        Assert.Equal("/src/beta", Assert.Single(result.Folders).Directory);
    }

    [Fact]
    public async Task A_folder_whose_name_merely_extends_the_memory_folders_does_not_lend_its_project()
    {
        var main = Project("/src/beta", cwd: null);
        Memory(main, "MEMORY.md", "beta");
        Project("/src/beta-other", "/src/beta-other");

        var result = await Push();

        Assert.Single(result.Skipped);
        Assert.Empty(_registry.Pushes);
    }

    [Fact]
    public async Task A_file_over_the_size_limit_is_reported_and_never_uploaded()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        Memory(alpha, "huge.md", new string('x', MemorySyncService.MaxFileBytes + 1));

        var result = await Push();

        Assert.Equal(["MEMORY.md"], Assert.Single(_registry.Pushes).Files);
        var oversized = Assert.Single(Assert.Single(result.Folders).Oversized);
        Assert.Equal("huge.md", oversized.Path);
    }

    [Fact]
    public async Task Status_reports_new_changed_and_deleted_files_without_the_registry()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        Memory(alpha, "port.md", "1234");
        Memory(alpha, "old.md", "stale");
        await Push();
        _registry.Calls = 0;
        _token = null;

        Memory(alpha, "port.md", "5678");
        Memory(alpha, "new.md", "fresh");
        File.Delete(Path.Combine(alpha, "memory", "old.md"));
        var status = Sut().Status(Registry, _root);

        var folder = Assert.Single(status.Folders);
        Assert.Equal(["new.md"], folder.New);
        Assert.Equal(["port.md"], folder.Changed);
        Assert.Equal(["old.md"], folder.Deleted);
        Assert.Equal(1, folder.UpToDate);
        Assert.False(status.FullySynced);
        Assert.Equal(0, _registry.Calls);
    }

    [Fact]
    public async Task A_hooks_push_backs_up_the_memory_of_its_sessions_checkout_even_from_a_worktree()
    {
        _projects.Worktree("/src/beta-wt", main: "/src/beta");
        var main = Project("/src/beta", "/src/beta");
        Memory(main, "MEMORY.md", "beta");
        var worktree = Project("/src/beta-wt", "/src/beta-wt");
        var other = Project("/src/alpha", "/src/alpha");
        Memory(other, "MEMORY.md", "alpha");

        var result = await Push(sessionPath: Transcript(worktree));

        Assert.True(result.Complete);
        var push = Assert.Single(_registry.Pushes);
        Assert.Equal("/src/beta-wt", push.Facts.WorkingDirectory);
        Assert.Equal(["MEMORY.md"], push.Files);
    }

    [Fact]
    public async Task A_push_with_changes_while_signed_out_fails_and_records_nothing()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        _token = null;

        var result = await Push();

        Assert.Equal(SessionSyncFailure.NotLoggedIn, result.Failure);
        Assert.Equal(0, Assert.Single(Sut().Status(Registry, _root).Folders).UpToDate);
    }

    [Fact]
    public async Task A_registry_that_forgot_the_machine_gets_it_registered_again_and_the_push_retried()
    {
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "MEMORY.md", "index");
        _registry.ForgetMachineOnce = true;

        var result = await Push();

        Assert.True(result.Complete);
        Assert.Equal(1, Assert.Single(result.Folders).Uploaded);
        Assert.Equal(2, _registry.MachineRegistrations);
    }

    // ── pull ───────────────────────────────────────────────────────────────────────

    private Task<MemoryPullResult> Pull(params string[] scan) =>
        Sut().PullAsync(new MemoryPullRequest(Registry, _root, scan), CancellationToken.None);

    // A real folder for a checkout, since a pull only resolves folders that exist.
    private string Checkout(string name)
    {
        var directory = Path.Combine(_root, "checkouts", name);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private string MemoryFile(string directory, string path) => Path.Combine(Folder(directory), "memory", path);

    [Fact]
    public async Task Pull_writes_a_projects_memory_into_the_folder_encoded_from_the_local_checkout_a_transcript_records()
    {
        var here = Checkout("protostar");
        Project(here, here);
        var project = _registry.RemoteProject("protostar", here, ("MEMORY.md", "index"), ("notes/port.md", "port 1234"));

        var result = await Pull();

        Assert.True(result.Complete);
        Assert.Equal(2, result.Written);
        Assert.Equal("index", File.ReadAllText(MemoryFile(here, "MEMORY.md")));
        Assert.Equal("port 1234", File.ReadAllText(MemoryFile(here, "notes/port.md")));
        Assert.Equal(project, _registry.ContentAsked.Single());
    }

    [Fact]
    public async Task Pull_tells_a_registry_that_records_pulls_which_files_the_checkout_now_holds_and_not_the_ones_it_kept()
    {
        var here = Checkout("protostar");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("protostar", here, ("MEMORY.md", "index"), ("new.md", "fresh"), ("port.md", "port 1234"));
        Memory(folder, "MEMORY.md", "index");
        Memory(folder, "port.md", "port 9999, edited here");
        _registry.Capabilities = [RegistryCapability.Memory, RegistryCapability.MemoryContent, RegistryCapability.MemoryPulledCopies];

        await Pull();

        var report = Assert.Single(_registry.PulledReports);
        Assert.Equal(project, report.Project);
        Assert.Equal(here, report.Facts.MainWorktree ?? report.Facts.Directory);
        Assert.Equal([("MEMORY.md", 1), ("new.md", 1)], report.Files.OrderBy(f => f.Path, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Pull_records_nothing_with_a_read_only_token_or_on_a_registry_that_does_not_list_the_feature()
    {
        var here = Checkout("protostar");
        Project(here, here);
        _registry.RemoteProject("protostar", here, ("MEMORY.md", "index"));

        _registry.Capabilities = null;
        await Pull();
        _registry.Capabilities = [RegistryCapability.Memory, RegistryCapability.MemoryContent];
        await Pull();
        _registry.Capabilities = [RegistryCapability.Memory, RegistryCapability.MemoryContent, RegistryCapability.MemoryPulledCopies];
        _session = SessionLookups.ReadOnlyToken(Registry);
        var result = await Pull();

        Assert.True(result.Complete);
        Assert.Empty(_registry.PulledReports);
    }

    // A checkout no transcript records, as after a clone: `sub` is a folder inside it, and `child` another checkout below it.
    private (string Here, string Sub, string Child) FreshCheckout()
    {
        var here = Checkout("fresh");
        var sub = Checkout(Path.Combine("fresh", "src"));
        var child = Checkout(Path.Combine("fresh", "vendored"));
        Directory.CreateDirectory(Path.Combine(child, ".git"));
        _projects.Worktree(here, main: here);
        _projects.Worktree(sub, main: here);
        _projects.Worktree(child, main: child);
        return (here, sub, child);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pull_reaches_the_checkout_it_starts_in_with_no_transcript_and_not_the_checkouts_below_it(bool fromSubfolder)
    {
        var (here, sub, child) = FreshCheckout();
        _registry.RemoteProject("fresh", here, ("MEMORY.md", "index"));
        _registry.RemoteProject("vendored", child, ("MEMORY.md", "not asked for"));

        var result = await Sut().PullAsync(new MemoryPullRequest(Registry, _root, [], fromSubfolder ? sub : here), CancellationToken.None);

        Assert.Equal("index", File.ReadAllText(MemoryFile(here, "MEMORY.md")));
        Assert.Equal(here, Assert.Single(result.Folders).Directory);
        Assert.Equal("vendored", Assert.Single(result.NotHere).ProjectName);
        Assert.False(Directory.Exists(Folder(child)));
    }

    [Fact]
    public async Task Pull_started_outside_git_adds_no_checkout()
    {
        var home = Checkout("home");
        _registry.RemoteProject("home", home, ("MEMORY.md", "index"));

        var result = await Sut().PullAsync(new MemoryPullRequest(Registry, _root, [], home), CancellationToken.None);

        Assert.Empty(result.Folders);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Push_backs_up_the_memory_of_the_checkout_it_starts_in_with_no_transcript(bool fromSubfolder)
    {
        var (here, sub, _) = FreshCheckout();
        Memory(Project(here, cwd: null), "MEMORY.md", "index");
        Memory(Project("/src/lost", cwd: null), "MEMORY.md", "lost");

        var result = await Sut().PushAsync(new MemoryPushRequest(Registry, _root, Start: fromSubfolder ? sub : here), CancellationToken.None);

        Assert.Equal(here, Assert.Single(result.Folders).Directory);
        Assert.Equal(1, result.Folders[0].Uploaded);
        Assert.Equal(_harness.ProjectFolderName("/src/lost"), Assert.Single(result.Skipped).Folder);
    }

    // ── a memory folder whose transcripts were cleaned up (cli#218) ──────────────────

    [Fact]
    public async Task A_memory_folder_with_no_transcript_is_backed_up_under_the_one_checkout_on_disk_named_like_it()
    {
        var repo = Checkout(Path.Combine("x", "my-repo"));
        _projects.Worktree(repo, main: repo);
        Memory(Project(repo, cwd: null), "MEMORY.md", "index");

        var result = await Push();

        Assert.Empty(result.Skipped);
        Assert.Equal((repo, 1), (Assert.Single(result.Folders).Directory, result.Folders[0].Uploaded));
        Assert.Equal(repo, Assert.Single(_registry.Pushes).Facts.WorkingDirectory);
    }

    [Fact]
    public async Task A_memory_folder_whose_name_fits_two_directories_on_disk_is_skipped_naming_both()
    {
        var dashed = Checkout(Path.Combine("x", "my-repo"));
        var nested = Checkout(Path.Combine("x", "my", "repo"));
        Memory(Project(dashed, cwd: null), "MEMORY.md", "index");

        var result = await Push();

        Assert.Empty(_registry.Pushes);
        var skipped = Assert.Single(result.Skipped);
        Assert.False(skipped.Shared);
        Assert.Equal($"Its name fits both {dashed} and {nested}, so its project is unknown.", skipped.Reason);
    }

    [Fact]
    public async Task A_memory_folder_no_directory_on_disk_is_named_like_keeps_the_reason_it_had()
    {
        Memory(Project(Path.Combine(_root, "checkouts", "gone"), cwd: null), "MEMORY.md", "index");

        var result = await Push();

        Assert.Equal("No transcript records the folder it belongs to, so its project is unknown.", Assert.Single(result.Skipped).Reason);
        Assert.Equal(1, _disk.Searches);
    }

    // ── memory nobody can place, under a stand-in (cli#219, registry ADR 0008) ─────────

    private void TakesStandIns() => _registry.Capabilities = [RegistryCapability.Memory, RegistryCapability.MemoryStandIn];

    [Fact]
    public async Task A_memory_folder_nobody_can_place_is_backed_up_under_its_stand_in_and_not_skipped()
    {
        TakesStandIns();
        var gone = Path.Combine(_root, "checkouts", "zoe");
        var folder = Project(gone, cwd: null);
        Memory(folder, "MEMORY.md", "index");

        var result = await Push();

        Assert.True(result.Complete);
        Assert.Empty(result.Skipped);
        Assert.Empty(_registry.Pushes);
        var pushed = Assert.Single(_registry.HarnessFolderPushes);
        Assert.Equal((new MemoryHarnessFolder("claude-code", Path.GetFileName(folder)), false), (pushed.Folder, pushed.Placing));
        var outcome = Assert.Single(result.Folders);
        Assert.Equal((Path.GetFileName(folder), 1), (outcome.Directory, outcome.Uploaded));
        Assert.EndsWith("(folder not found)", outcome.ProjectName, StringComparison.Ordinal);
        Assert.NotNull(_ledger.StandIn(new Uri(Registry), Path.Combine(folder, "memory")));
    }

    [Fact]
    public async Task A_stand_ins_folder_with_nothing_new_makes_no_network_call()
    {
        TakesStandIns();
        Memory(Project(Path.Combine(_root, "checkouts", "zoe"), cwd: null), "MEMORY.md", "index");
        await Push();
        _registry.Calls = 0;

        var result = await Push();

        Assert.Equal(0, _registry.Calls);
        Assert.Equal(1, Assert.Single(result.Folders).UpToDate);
    }

    [Fact]
    public async Task A_memory_folder_whose_name_fits_two_directories_goes_to_its_stand_in()
    {
        TakesStandIns();
        var dashed = Checkout(Path.Combine("x", "my-repo"));
        Checkout(Path.Combine("x", "my", "repo"));
        Memory(Project(dashed, cwd: null), "MEMORY.md", "index");

        var result = await Push();

        Assert.Empty(result.Skipped);
        Assert.Single(_registry.HarnessFolderPushes);
    }

    [Fact]
    public async Task A_registry_that_lists_no_stand_in_capability_gets_no_push_and_the_folder_keeps_its_reason()
    {
        _registry.Capabilities = [RegistryCapability.Memory];
        Memory(Project(Path.Combine(_root, "checkouts", "gone"), cwd: null), "MEMORY.md", "index");

        var result = await Push();

        Assert.Empty(_registry.HarnessFolderPushes);
        Assert.Empty(result.Folders);
        Assert.Equal("No transcript records the folder it belongs to, so its project is unknown.", Assert.Single(result.Skipped).Reason);
    }

    [Fact]
    public async Task Once_the_folder_is_placed_every_file_is_sent_once_with_its_name_and_no_base_then_nothing()
    {
        TakesStandIns();
        var zoe = Path.Combine(_root, "checkouts", "zoe");
        var folder = Project(zoe, cwd: null);
        Memory(folder, "MEMORY.md", "index");
        Memory(folder, "port.md", "port 1234");
        await Push();
        Memory(folder, "port.md", "port 5678");
        await Push();

        Checkout("zoe");
        _projects.Worktree(zoe, main: zoe);
        var placed = await Push();

        var placing = _registry.HarnessFolderPushes[^1];
        Assert.True(placing.Placing);
        Assert.Equal(["MEMORY.md", "port.md"], placing.Files.Order());
        Assert.Equal(zoe, Assert.Single(_registry.Pushes).Facts.Directory);
        Assert.All(_registry.SentBase.Values, b => Assert.Null(b));
        Assert.Empty(placed.Skipped);
        Assert.Equal(zoe, Assert.Single(placed.Folders).Directory);
        Assert.Null(_ledger.StandIn(new Uri(Registry), Path.Combine(folder, "memory")));
        Assert.True(placed.Folders[0].Placed);
        var text = Rendered(() => MemoryPresenter.RenderPush(placed, new FakeCatalog(_harness)));
        Assert.Contains($"Memory of {Path.GetFileName(folder)}, backed up when nobody could place it, is filed under zoe now.", text);

        _registry.Calls = 0;
        var after = await Push();
        Assert.Equal(0, _registry.Calls);
        Assert.Equal(2, Assert.Single(after.Folders).UpToDate);
    }

    [Fact]
    public async Task A_folder_whose_recorded_checkout_was_replaced_is_still_skipped_not_put_under_a_stand_in()
    {
        TakesStandIns();
        var here = Checkout("here");
        _projects.Worktree(here, main: here);
        var folder = Project(here, here);
        Memory(folder, "MEMORY.md", "index");
        await Push();
        File.Delete(Transcript(folder));
        _projects.Worktree(here, main: here, root: 'b');

        var result = await Push();

        Assert.Empty(_registry.HarnessFolderPushes);
        Assert.Contains("no longer that checkout", Assert.Single(result.Skipped).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_pushed_once_keeps_resolving_from_the_ledger_after_its_transcripts_are_deleted()
    {
        var repo = Checkout("kept");
        _projects.Worktree(repo, main: repo);
        var folder = Project(repo, repo);
        Memory(folder, "MEMORY.md", "index");
        await Push();
        Assert.Equal(0, _disk.Searches);

        File.Delete(Transcript(folder));
        File.WriteAllText(MemoryFile(repo, "MEMORY.md"), "index, edited");
        var result = await Push();

        Assert.Empty(result.Skipped);
        Assert.Equal((repo, 1), (Assert.Single(result.Folders).Directory, result.Folders[0].Uploaded));
        Assert.Equal(2, _registry.Versions(repo, "MEMORY.md"));
        Assert.Equal(0, _disk.Searches);
    }

    [Fact]
    public async Task A_folder_already_up_to_date_records_its_checkout_on_the_next_push()
    {
        var repo = Checkout("kept");
        _projects.Worktree(repo, main: repo);
        var folder = Project(repo, repo);
        Memory(folder, "MEMORY.md", "index");
        await Push();
        _ledger.ForgetCheckouts();

        await Push();
        File.Delete(Transcript(folder));
        var status = Sut().Status(Registry, _root);

        Assert.Equal(repo, Assert.Single(status.Folders).Directory);
        Assert.Equal(0, _disk.Searches);
    }

    [Fact]
    public async Task A_worktrees_own_folder_records_no_checkout_it_could_never_be_found_by()
    {
        var main = Checkout("main");
        var worktree = Checkout("main-wt");
        _projects.Worktree(worktree, main: main);
        var folder = Project(worktree, worktree);
        Memory(folder, "MEMORY.md", "index");

        await Push();

        Assert.Null(_ledger.Checkout(new Uri(Registry), Path.Combine(folder, "memory")));
    }

    [Fact]
    public async Task A_hooks_push_never_searches_the_disk()
    {
        var repo = Checkout("hooked");
        _projects.Worktree(repo, main: repo);
        var folder = Project(repo, repo);
        Memory(folder, "MEMORY.md", "index");
        Memory(Project(Checkout("orphan"), cwd: null), "MEMORY.md", "orphan");

        await Push(sessionPath: Transcript(folder));

        Assert.Equal(0, _disk.Searches);
    }

    [Fact]
    public async Task Status_text_names_no_worktree_folder_and_counts_them_on_one_line()
    {
        _projects.Worktree("/src/beta-wt", main: "/src/beta");
        _projects.Worktree("/src/beta", main: "/src/beta");
        Memory(Project("/src/beta", "/src/beta"), "MEMORY.md", "beta");
        Memory(Project("/src/beta-wt", "/src/beta-wt"), "stray.md", "stray");
        Memory(Project("/src/lost", cwd: null), "MEMORY.md", "lost");
        await Push();

        var text = Rendered(() => MemoryPresenter.RenderStatus(Sut().Status(Registry, _root), new FakeCatalog(_harness)));

        Assert.DoesNotContain("-src-beta-wt", text);
        Assert.DoesNotContain("shares one memory folder", text);
        Assert.Contains("Memory of 1 worktree is backed up from its main worktree's folder.", text);
        Assert.DoesNotContain("Skipped memory folder", text);
    }

    private static string Rendered(Action render)
    {
        var output = new StringWriter();
        var console = Spectre.Console.AnsiConsole.Create(new Spectre.Console.AnsiConsoleSettings
        {
            Ansi = Spectre.Console.AnsiSupport.No,
            ColorSystem = Spectre.Console.ColorSystemSupport.NoColors,
            Out = new Spectre.Console.AnsiConsoleOutput(output),
            Interactive = Spectre.Console.InteractionSupport.No,
        });
        console.Profile.Width = 1000;
        using (FlowConsole.Capture(console))
            render();
        return output.ToString();
    }

    // ── a memory folder a pull wrote, and the checkout it recorded (cli#180) ──────────

    // A fresh checkout's memory, pulled from inside it, as `sync` does in a container: no transcript records it.
    private async Task<string> PulledFromInside()
    {
        var (here, _, _) = FreshCheckout();
        _registry.RemoteProject("fresh", here, ("MEMORY.md", "index"));
        await Sut().PullAsync(new MemoryPullRequest(Registry, _root, [], here), CancellationToken.None);
        return here;
    }

    private Task<MemoryPushResult> PushFromElsewhere() =>
        Sut().PushAsync(new MemoryPushRequest(Registry, _root, Start: Checkout("elsewhere")), CancellationToken.None);

    [Fact]
    public async Task A_folder_a_pull_wrote_is_pushed_from_any_folder_and_never_reported_as_skipped()
    {
        var here = await PulledFromInside();
        File.WriteAllText(MemoryFile(here, "MEMORY.md"), "index, edited");

        var result = await PushFromElsewhere();

        Assert.Empty(result.Skipped);
        Assert.Equal((here, 1), (Assert.Single(result.Folders).Directory, result.Folders[0].Uploaded));
        Assert.Equal(here, Assert.Single(_registry.Pushes).Facts.WorkingDirectory);
    }

    [Fact]
    public async Task A_folder_a_pull_wrote_is_pulled_into_again_from_any_folder()
    {
        var here = await PulledFromInside();
        _registry.Change(_registry.ContentAsked.Single(), "MEMORY.md", "index, from the laptop", "laptop");

        var result = await Sut().PullAsync(new MemoryPullRequest(Registry, _root, [], Checkout("elsewhere")), CancellationToken.None);

        Assert.Equal(here, Assert.Single(result.Folders).Directory);
        Assert.Equal("index, from the laptop", File.ReadAllText(MemoryFile(here, "MEMORY.md")));
    }

    [Theory]
    [InlineData("replaced")]
    [InlineData("deleted")]
    [InlineData("not git any more")]
    public async Task A_checkout_no_longer_the_one_recorded_gets_nothing_sent_or_written(string change)
    {
        var here = await PulledFromInside();
        File.WriteAllText(MemoryFile(here, "MEMORY.md"), "index, edited");
        _registry.Change(_registry.ContentAsked.Single(), "MEMORY.md", "index, from the laptop", "laptop");
        if (change == "replaced")
            _projects.Worktree(here, main: here, root: 'b');
        else if (change == "deleted")
            Directory.Delete(here, recursive: true);
        else
            _projects.NotGit(here);

        var push = await PushFromElsewhere();
        var pull = await Sut().PullAsync(new MemoryPullRequest(Registry, _root, [], Checkout("elsewhere")), CancellationToken.None);

        Assert.Empty(_registry.Pushes);
        Assert.Empty(push.Folders);
        Assert.Equal($"It was backed up or pulled for {here}, which is no longer that checkout, so its project is unknown.", Assert.Single(push.Skipped).Reason);
        Assert.Equal(0, _disk.Searches);
        Assert.Empty(pull.Folders);
        Assert.Equal("index, edited", File.ReadAllText(MemoryFile(here, "MEMORY.md")));
    }

    [Fact]
    public async Task A_transcript_in_the_folder_wins_over_the_record()
    {
        var here = await PulledFromInside();
        var transcribed = Checkout("transcribed");
        File.WriteAllText(Path.Combine(Folder(here), Guid.NewGuid() + ".jsonl"), System.Text.Json.JsonSerializer.Serialize(new { type = "user", cwd = transcribed }) + "\n");
        File.WriteAllText(MemoryFile(here, "MEMORY.md"), "index, edited");

        await PushFromElsewhere();

        Assert.Equal(transcribed, Assert.Single(_registry.Pushes).Facts.WorkingDirectory);
    }

    [Fact]
    public async Task A_push_reports_the_conflict_copies_an_earlier_pull_left()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "mine"));
        await Pull();
        _registry.Change(project, "port.md", "theirs", "laptop", parallel: true);
        await Pull();

        var push = await Push();

        Assert.Equal(["port.from-laptop.md"], Assert.Single(push.Folders).Conflicts);
    }

    [Fact]
    public async Task A_push_after_a_pull_sends_nothing_back()
    {
        var here = Checkout("protostar");
        Project(here, here);
        _registry.RemoteProject("protostar", here, ("MEMORY.md", "index"));
        await Pull();
        _registry.Calls = 0;

        var push = await Push();

        Assert.Empty(_registry.Pushes);
        Assert.Equal(0, _registry.Calls);
        Assert.Equal(1, Assert.Single(push.Folders).UpToDate);
    }

    [Fact]
    public async Task A_stand_in_is_never_pulled_nor_reported_as_a_project_to_clone()
    {
        _registry.RemoteProject("zoe (folder not found)", "-home-me-zoe", ("MEMORY.md", "zoe"));
        _registry.MarkStandIn("zoe (folder not found)");

        var result = await Pull();

        Assert.Empty(result.NotHere);
        Assert.Empty(result.Folders);
        Assert.Empty(_registry.ContentAsked);
    }

    [Fact]
    public async Task A_project_with_no_checkout_here_is_reported_and_nothing_is_written_for_it()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "alpha"));
        _registry.RemoteProject("beta", "/elsewhere/beta", ("MEMORY.md", "beta"));

        var result = await Pull();

        Assert.Equal("beta", Assert.Single(result.NotHere).ProjectName);
        Assert.Equal("alpha", Assert.Single(result.Folders).ProjectName);
        Assert.False(Directory.Exists(Folder("/elsewhere/beta")));
    }

    [Fact]
    public async Task A_file_unchanged_here_since_the_last_sync_is_fast_forwarded_to_another_machines_newer_version()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        await Pull();
        _registry.Change(project, "port.md", "port 5678", "laptop");

        var result = await Pull();
        await Push();

        Assert.Equal("port 5678", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.Equal(1, Assert.Single(result.Folders).Updated);
        Assert.Empty(Assert.Single(result.Folders).Notes);
        Assert.Empty(_registry.Pushes);
    }

    [Fact]
    public async Task A_version_made_in_parallel_without_this_machines_base_conflicts_even_with_the_file_unchanged_here()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "mine, pushed"));
        await Pull();
        _registry.Change(project, "port.md", "the laptop's, never having seen mine", "laptop", parallel: true);

        var result = await Pull();

        Assert.Equal("mine, pushed", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.Equal("the laptop's, never having seen mine", File.ReadAllText(MemoryFile(here, "port.from-laptop.md")));
        Assert.Equal(MemoryPullNoteKind.Conflicted, Assert.Single(Assert.Single(result.Folders).Notes).Kind);
    }

    [Fact]
    public async Task An_index_made_in_parallel_is_merged_not_fast_forwarded_so_no_line_is_lost()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("MEMORY.md", "- [Deploy](deploy.md): deploy\n"));
        await Pull();
        _registry.Change(project, "MEMORY.md", "- [Tests](tests.md): tests\n", "desktop", parallel: true);

        await Pull();

        Assert.Equal("- [Deploy](deploy.md): deploy\n- [Tests](tests.md): tests\n", File.ReadAllText(MemoryFile(here, "MEMORY.md")));
    }

    [Fact]
    public async Task An_older_version_another_copy_still_holds_is_never_taken()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        _registry.Change(project, "port.md", "v2", "laptop");
        await Pull();
        _registry.Revert(project, "port.md", "v1", 1);

        var result = await Pull();

        Assert.Equal("v2", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.Empty(Assert.Single(result.Folders).Notes);
    }

    [Fact]
    public async Task A_push_sends_the_version_each_file_was_edited_from()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        await Pull();
        Memory(folder, "port.md", "v2");
        Memory(folder, "new.md", "new");

        await Push();

        Assert.Equal(1, _registry.SentBase["port.md"]);
        Assert.Null(_registry.SentBase["new.md"]);
    }

    [Fact]
    public async Task A_push_sends_the_id_of_the_file_its_base_numbers()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        _registry.GiveIds(project);
        await Pull();
        Memory(folder, "port.md", "v2");

        await Push();

        Assert.Equal((1, _registry.IdOf(project, "port.md")), (_registry.SentBase["port.md"], _registry.SentId["port.md"]));
    }

    [Fact]
    public async Task A_version_of_another_file_at_the_path_is_never_taken_for_one_that_builds_on_this_machines()
    {
        // After a link merged this folder's file into the target's (registry#160), the same numbers name other content.
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "mine"));
        _registry.GiveIds(project);
        await Pull();
        _registry.Merged(project, "port.md", "the desktop's", "desktop");

        var result = await Pull();

        Assert.Equal("mine", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.Equal("the desktop's", File.ReadAllText(MemoryFile(here, "port.from-desktop.md")));
        Assert.Equal(MemoryPullNoteKind.Conflicted, Assert.Single(Assert.Single(result.Folders).Notes).Kind);
    }

    private Task<MemoryMoveResult> Move(Guid id, string to, string? path = null, bool merge = false) =>
        Sut().MoveAsync(new MemoryMoveRequest(Registry, id, to, path, merge), CancellationToken.None);

    private void Moves() => _registry.Capabilities = [RegistryCapability.Memory, RegistryCapability.MemoryContent, RegistryCapability.MemoryMove];

    [Fact]
    public async Task A_file_moved_to_another_project_leaves_the_old_checkout_where_unchanged_and_arrives_in_the_new_one()
    {
        Moves();
        var parent = Checkout("void-projects");
        var repo = Checkout("protostar");
        Project(parent, parent);
        Project(repo, repo);
        var from = _registry.RemoteProject("void-projects", parent, ("MEMORY.md", "- parent\n"), ("protostar-ports.md", "port 7860"));
        var to = _registry.RemoteProject("protostar", repo, ("MEMORY.md", "- protostar\n"));
        _registry.GiveIds(from);
        _registry.GiveIds(to);
        await Pull();
        var id = _registry.IdOf(from, "protostar-ports.md");

        var moved = await Move(id, "protostar");
        var pull = await Pull();

        Assert.Equal((MemoryMoveOutcome.Moved, id), (moved.Outcome, moved.Answer!.Id));
        Assert.False(File.Exists(MemoryFile(parent, "protostar-ports.md")));
        Assert.Equal("port 7860", File.ReadAllText(MemoryFile(repo, "protostar-ports.md")));
        var note = Assert.Single(pull.Folders.SelectMany(f => f.Notes));
        Assert.Equal(("protostar-ports.md", MemoryPullNoteKind.MovedAway, "protostar"), (note.Path, note.Kind, note.Detail));
        await Push();
        Assert.Empty(_registry.Pushes);
    }

    [Fact]
    public async Task A_moved_file_changed_here_is_kept_and_never_pushed_back_to_the_old_project()
    {
        Moves();
        var parent = Checkout("void-projects");
        var repo = Checkout("protostar");
        var folder = Project(parent, parent);
        Project(repo, repo);
        var from = _registry.RemoteProject("void-projects", parent, ("protostar-ports.md", "port 7860"));
        _registry.RemoteProject("protostar", repo, ("MEMORY.md", "- protostar\n"));
        _registry.GiveIds(from);
        await Pull();
        Memory(folder, "protostar-ports.md", "port 7860, and 7861 for postgres");

        await Move(_registry.IdOf(from, "protostar-ports.md"), "protostar");
        var pull = await Pull();
        await Push();

        Assert.Equal("port 7860, and 7861 for postgres", File.ReadAllText(MemoryFile(parent, "protostar-ports.md")));
        Assert.Equal(MemoryPullNoteKind.MovedKept, Assert.Single(pull.Folders.SelectMany(f => f.Notes)).Kind);
        Assert.Empty(_registry.Pushes);
        var status = Sut().Status(Registry, _root);
        Assert.Equal(new MovedMemoryFile("protostar-ports.md", "protostar"), Assert.Single(status.Folders.SelectMany(f => f.Moved)));
        Assert.False(status.FullySynced);

        File.Delete(MemoryFile(parent, "protostar-ports.md"));
        Assert.True(Sut().Status(Registry, _root).FullySynced);
    }

    [Fact]
    public async Task A_move_onto_a_path_in_use_stops_naming_that_file_unless_merged()
    {
        Moves();
        var parent = Checkout("void-projects");
        var repo = Checkout("protostar");
        var from = _registry.RemoteProject("void-projects", parent, ("MEMORY.md", "- parent\n"));
        var to = _registry.RemoteProject("protostar", repo, ("MEMORY.md", "- protostar\n"));
        var id = _registry.IdOf(from, "MEMORY.md");

        var refused = await Move(id, "protostar");
        var merged = await Move(id, "protostar", merge: true);

        Assert.Equal((MemoryMoveOutcome.PathTaken, _registry.IdOf(to, "MEMORY.md")), (refused.Outcome, refused.Answer!.TakenBy));
        Assert.Equal((MemoryMoveOutcome.Merged, _registry.IdOf(to, "MEMORY.md")), (merged.Outcome, merged.Answer!.Id));
    }

    [Fact]
    public async Task A_registry_without_moves_is_named_as_too_old_and_nothing_is_sent()
    {
        _registry.Capabilities = [RegistryCapability.Memory, RegistryCapability.MemoryContent];

        var result = await Move(Guid.NewGuid(), "protostar");

        Assert.Equal(MemoryMoveOutcome.Failed, result.Outcome);
        Assert.Contains("moving memory files between projects", result.Detail);
    }

    [Fact]
    public async Task A_file_changed_only_here_is_left_for_the_next_push_and_not_reported()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        await Pull();
        Memory(folder, "port.md", "port 9999, mine");

        var result = await Pull();
        await Push();

        Assert.Equal("port 9999, mine", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.Empty(Assert.Single(result.Folders).Notes);
        Assert.Equal(["port.md"], Assert.Single(_registry.Pushes).Files);
    }

    [Fact]
    public async Task A_file_changed_here_and_on_another_machine_keeps_both_with_the_other_beside_it_and_a_pointer_in_the_index()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("MEMORY.md", "- [Port](notes/port.md): the port\n"), ("notes/port.md", "port 1234"));
        await Pull();
        Memory(folder, "notes/port.md", "port 1234, then mine");
        _registry.Change(project, "notes/port.md", "port 1234, then the laptop's", "Blake's Laptop");

        var result = await Pull();

        Assert.Equal("port 1234, then mine", File.ReadAllText(MemoryFile(here, "notes/port.md")));
        Assert.Equal("port 1234, then the laptop's", File.ReadAllText(MemoryFile(here, "notes/port.from-Blake-s-Laptop.md")));
        var note = Assert.Single(Assert.Single(result.Folders).Notes);
        Assert.Equal(("notes/port.md", MemoryPullNoteKind.Conflicted, "notes/port.from-Blake-s-Laptop.md"), (note.Path, note.Kind, note.Detail));
        Assert.Equal(["Blake's Laptop"], note.Machines);
        var index = File.ReadAllLines(MemoryFile(here, "MEMORY.md"));
        Assert.StartsWith("- [Conflict: notes/port.md as Blake-s-Laptop changed it](notes/port.from-Blake-s-Laptop.md)", index[0]);
        Assert.Equal("- [Port](notes/port.md): the port", index[1]);
    }

    [Fact]
    public async Task Pulling_a_conflict_again_makes_no_second_copy_and_reports_nothing_new()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        await Pull();
        Memory(folder, "port.md", "mine");
        _registry.Change(project, "port.md", "theirs", "laptop");
        await Pull();
        var index = File.ReadAllText(MemoryFile(here, "MEMORY.md"));

        var again = await Pull();

        Assert.Empty(Assert.Single(again.Folders).Notes);
        Assert.Equal(["MEMORY.md", "port.from-laptop.md", "port.md"], Directory.GetFiles(Path.Combine(folder, "memory")).Select(Path.GetFileName).Order());
        Assert.Equal(index, File.ReadAllText(MemoryFile(here, "MEMORY.md")));
    }

    [Fact]
    public async Task A_conflict_copy_never_overwrites_a_different_file_of_that_name()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        await Pull();
        Memory(folder, "port.md", "mine");
        Memory(folder, "port.from-laptop.md", "an older conflict");
        _registry.Change(project, "port.md", "theirs", "laptop");

        var result = await Pull();

        Assert.Equal("an older conflict", File.ReadAllText(MemoryFile(here, "port.from-laptop.md")));
        Assert.Equal("theirs", File.ReadAllText(MemoryFile(here, "port.from-laptop-2.md")));
        Assert.Equal("port.from-laptop-2.md", Assert.Single(Assert.Single(result.Folders).Notes).Detail);
    }

    [Fact]
    public async Task The_next_push_sends_the_kept_file_but_never_the_conflict_copy_or_its_pointer()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("MEMORY.md", "- [Port](port.md): the port\n"), ("port.md", "v1"));
        await Pull();
        Memory(folder, "port.md", "mine");
        _registry.Change(project, "port.md", "theirs", "laptop");
        await Pull();
        File.AppendAllText(MemoryFile(here, "MEMORY.md"), "- [Build](build.md): how to build\n");

        await Push();
        var status = Sut().Status(Registry, _root);

        Assert.Equal(["MEMORY.md", "port.md"], Assert.Single(_registry.Pushes).Files.Order());
        Assert.Equal("- [Port](port.md): the port\n- [Build](build.md): how to build\n", _registry.Sent["MEMORY.md"]);
        Assert.Equal(["port.from-laptop.md"], Assert.Single(status.Folders).Conflicts);
        Assert.Equal(0, Assert.Single(status.Folders).Pending);
        Assert.False(status.FullySynced);
    }

    [Fact]
    public async Task A_conflict_copy_the_user_deleted_loses_its_pointer_and_status_is_clear_again()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("MEMORY.md", "- [Port](port.md): the port\n"), ("port.md", "v1"));
        await Pull();
        Memory(folder, "port.md", "mine");
        _registry.Change(project, "port.md", "theirs", "laptop");
        await Pull();
        await Push();

        File.Delete(MemoryFile(here, "port.from-laptop.md"));
        await Pull();

        Assert.Equal("- [Port](port.md): the port\n", File.ReadAllText(MemoryFile(here, "MEMORY.md")));
        Assert.True(Sut().Status(Registry, _root).FullySynced);
    }

    [Fact]
    public async Task Keeping_a_version_the_registry_already_has_and_deleting_the_copy_settles_the_conflict()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        await Pull();
        Memory(folder, "port.md", "mine");
        await Push();
        _registry.Change(project, "port.md", "theirs", "laptop", parallel: true);
        await Pull();
        File.Delete(MemoryFile(here, "port.from-laptop.md"));
        var push = await Push();

        var result = await Pull();

        Assert.Equal(1, Assert.Single(push.Folders).UpToDate);
        Assert.Empty(Assert.Single(result.Folders).Notes);
        Assert.False(File.Exists(MemoryFile(here, "port.from-laptop.md")));
        Assert.Equal("mine", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.True(Sut().Status(Registry, _root).FullySynced);
    }

    [Fact]
    public async Task A_later_edit_on_the_other_machine_still_arrives_after_its_conflict_was_settled()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        await Pull();
        Memory(folder, "port.md", "mine");
        await Push();
        _registry.Change(project, "port.md", "theirs", "laptop", parallel: true);
        await Pull();
        File.Delete(MemoryFile(here, "port.from-laptop.md"));
        await Push();
        await Pull();
        _registry.Change(project, "port.md", "theirs, edited again", "laptop");

        var result = await Pull();

        Assert.Equal("theirs, edited again", File.ReadAllText(MemoryFile(here, "port.from-laptop.md")));
        Assert.Equal(MemoryPullNoteKind.Conflicted, Assert.Single(Assert.Single(result.Folders).Notes).Kind);
        Assert.Equal("mine", File.ReadAllText(MemoryFile(here, "port.md")));
    }

    [Fact]
    public async Task The_index_changed_on_both_sides_is_merged_line_by_line_keeping_local_order_and_every_line()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("MEMORY.md", "- [A](a.md): a\n- [B](b.md): b\n"));
        await Pull();
        Memory(folder, "MEMORY.md", "- [B](b.md): b\n- [A](a.md): a\n- [Mine](mine.md): mine\n");
        _registry.Change(project, "MEMORY.md", "- [A](a.md): a\n- [Theirs](theirs.md): theirs\n", "laptop");

        var result = await Pull();
        await Push();

        Assert.Equal(
            "- [B](b.md): b\n- [A](a.md): a\n- [Mine](mine.md): mine\n- [Theirs](theirs.md): theirs\n",
            File.ReadAllText(MemoryFile(here, "MEMORY.md")));
        var note = Assert.Single(Assert.Single(result.Folders).Notes);
        Assert.Equal((MemoryPullNoteKind.Merged, "1"), (note.Kind, note.Detail));
        Assert.Equal(["MEMORY.md"], Assert.Single(_registry.Pushes).Files);
    }

    [Fact]
    public async Task An_index_that_already_has_every_remote_line_is_merged_once_silently_and_not_again()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        Memory(folder, "MEMORY.md", "- [A](a.md): a\n- [B](b.md): b\n");
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "- [B](b.md): b\n"));

        var first = await Pull();
        var second = await Pull();

        Assert.Empty(Assert.Single(first.Folders).Notes);
        Assert.Empty(Assert.Single(second.Folders).Notes);
        Assert.Equal("- [A](a.md): a\n- [B](b.md): b\n", File.ReadAllText(MemoryFile(here, "MEMORY.md")));
    }

    [Fact]
    public async Task A_merged_index_longer_than_claude_code_loads_is_reported()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        Memory(folder, "MEMORY.md", string.Concat(Enumerable.Range(0, 150).Select(i => $"- [Mine {i}](mine{i}.md): mine\n")));
        _registry.RemoteProject("alpha", here, ("MEMORY.md", string.Concat(Enumerable.Range(0, 100).Select(i => $"- [Theirs {i}](theirs{i}.md): theirs\n"))));

        var result = await Pull();

        Assert.Equal(250, File.ReadAllLines(MemoryFile(here, "MEMORY.md")).Length);
        var note = Assert.Single(Assert.Single(result.Folders).Notes, n => n.Kind == MemoryPullNoteKind.IndexTooLong);
        Assert.Equal("250", note.Detail);
    }

    [Fact]
    public async Task An_index_here_that_was_never_synced_is_merged_with_the_registrys_not_replaced()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        Memory(folder, "MEMORY.md", "- [Mine](mine.md): mine\n");
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "- [Theirs](theirs.md): theirs\n"), ("theirs.md", "1234"));

        var result = await Pull();

        Assert.Equal("- [Mine](mine.md): mine\n- [Theirs](theirs.md): theirs\n", File.ReadAllText(MemoryFile(here, "MEMORY.md")));
        Assert.Equal("1234", File.ReadAllText(MemoryFile(here, "theirs.md")));
        Assert.Equal(MemoryPullNoteKind.Merged, Assert.Single(Assert.Single(result.Folders).Notes).Kind);
        Assert.True(result.Complete);
    }

    [Fact]
    public async Task A_file_deleted_here_and_changed_on_another_machine_since_comes_back_and_says_so()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        await Pull();
        File.Delete(MemoryFile(here, "port.md"));
        await Push();
        _registry.Change(project, "port.md", "v2 from the laptop", "laptop");

        var result = await Pull();
        _registry.Pushes.Clear();
        await Push();

        Assert.Equal("v2 from the laptop", File.ReadAllText(MemoryFile(here, "port.md")));
        var note = Assert.Single(Assert.Single(result.Folders).Notes);
        Assert.Equal((MemoryPullNoteKind.Restored, "laptop"), (note.Kind, Assert.Single(note.Machines)));
        // The registry recorded it deleted on this machine; the push tells it the file is here again.
        Assert.Equal(["port.md"], Assert.Single(_registry.Pushes).Files);
    }

    [Fact]
    public async Task A_pulled_file_deleted_here_stays_deleted_after_a_push_the_registry_answers_unknown()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        await Pull();
        File.Delete(MemoryFile(here, "port.md"));
        var push = await Push();

        var result = await Pull();

        Assert.Equal(1, Assert.Single(push.Folders).Deleted);
        Assert.False(File.Exists(MemoryFile(here, "port.md")));
        Assert.Equal(MemoryPullNoteKind.DeletedHere, Assert.Single(Assert.Single(result.Folders).Notes).Kind);
    }

    [Fact]
    public async Task This_checkouts_own_deletion_is_not_reported_as_a_deletion_elsewhere()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        _registry.MarkDeleted(project, "port.md", "test", everywhere: false, machineId: FakeMachine.Id, folder: here);
        Memory(Folder(here), "port.md", "v1");

        var result = await Pull();

        Assert.Empty(Assert.Single(result.Folders).Notes);
    }

    [Fact]
    public async Task A_conflict_copy_is_never_sent_by_a_push()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        Memory(folder, "MEMORY.md", "index");
        Memory(folder, "port.from-laptop.md", "theirs");

        await Push();

        Assert.Equal(["MEMORY.md"], Assert.Single(_registry.Pushes).Files);
    }

    [Fact]
    public async Task A_file_already_here_with_the_registrys_content_is_counted_and_recorded()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        Memory(folder, "MEMORY.md", "same");
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "same"));

        var result = await Pull();
        await Push();

        Assert.Equal(1, Assert.Single(result.Folders).UpToDate);
        Assert.Empty(_registry.Pushes);
    }

    [Fact]
    public async Task Deletions_are_reported_and_never_applied_here()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        Memory(folder, "kept.md", "still here");
        var project = _registry.RemoteProject("alpha", here, ("kept.md", "still here"), ("gone.md", "everywhere"), ("mine.md", "deleted here"));
        _registry.MarkDeleted(project, "kept.md", "laptop", everywhere: false);
        _registry.MarkDeleted(project, "gone.md", "laptop", everywhere: true);
        _ledger.Save(new Uri(Registry), Path.GetFullPath(Path.Combine(folder, "memory")),
            new Dictionary<string, MemoryLedgerEntry> { ["mine.md"] = new("x", 1, DateTimeOffset.UnixEpoch, 1, DateTimeOffset.UnixEpoch) });

        var result = await Pull();

        Assert.Equal("still here", File.ReadAllText(MemoryFile(here, "kept.md")));
        Assert.False(File.Exists(MemoryFile(here, "gone.md")));
        Assert.False(File.Exists(MemoryFile(here, "mine.md")));
        var notes = Assert.Single(result.Folders).Notes.Select(n => (n.Path, n.Kind)).ToList();
        Assert.Equal(
            [("gone.md", MemoryPullNoteKind.DeletedEverywhere), ("kept.md", MemoryPullNoteKind.DeletedElsewhere), ("mine.md", MemoryPullNoteKind.DeletedHere)],
            notes);
        Assert.Equal(["laptop"], Assert.Single(result.Folders).Notes.Single(n => n.Path == "kept.md").Machines);
    }

    [Fact]
    public async Task Two_checkouts_of_one_project_each_get_its_memory()
    {
        var first = Checkout("one");
        var second = Checkout("two");
        Project(first, first);
        Project(second, second);
        var project = _registry.RemoteProject("repo", first, ("MEMORY.md", "index"));
        _registry.SameProject(second, project);

        var result = await Pull();

        Assert.Equal(2, result.Folders.Count);
        Assert.True(File.Exists(MemoryFile(first, "MEMORY.md")));
        Assert.True(File.Exists(MemoryFile(second, "MEMORY.md")));
        Assert.Single(_registry.ContentAsked);
    }

    [Fact]
    public async Task Memory_goes_to_the_main_worktrees_folder_when_the_transcript_is_from_a_linked_worktree()
    {
        var main = Checkout("beta");
        var worktree = Checkout("beta-wt");
        _projects.Worktree(worktree, main);
        Project(worktree, worktree);
        _registry.RemoteProject("beta", main, ("MEMORY.md", "beta"));

        await Pull();

        Assert.True(File.Exists(MemoryFile(main, "MEMORY.md")));
        Assert.False(Directory.Exists(Path.Combine(Folder(worktree), "memory")));
    }

    [Fact]
    public async Task A_transcript_of_a_folder_that_no_longer_exists_is_not_a_checkout()
    {
        var gone = Path.Combine(_root, "checkouts", "deleted");
        Project(gone, gone);
        _registry.RemoteProject("deleted", gone, ("MEMORY.md", "x"));

        var result = await Pull();

        Assert.Single(result.NotHere);
        Assert.DoesNotContain(gone, _projects.Asked);
    }

    [Fact]
    public async Task Scan_finds_a_checkout_the_harness_has_never_opened()
    {
        var parent = Path.Combine(_root, "src");
        var repo = Path.Combine(parent, "gamma");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(Path.Combine(parent, "not-a-repo"));
        _registry.RemoteProject("gamma", repo, ("MEMORY.md", "gamma"));

        var result = await Pull(parent);

        Assert.Equal(1, result.Written);
        Assert.True(File.Exists(MemoryFile(repo, "MEMORY.md")));
        Assert.DoesNotContain(Path.Combine(parent, "not-a-repo"), _projects.Asked);
    }

    [Fact]
    public async Task A_path_that_leaves_the_memory_folder_or_content_that_fails_its_hash_is_refused()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("../escape.md", "x"), ("ok.md", "fine"), ("tampered.md", "y"));
        _registry.Tamper(project, "tampered.md");

        var result = await Pull();

        Assert.False(File.Exists(Path.Combine(Folder(here), "escape.md")));
        Assert.False(File.Exists(MemoryFile(here, "tampered.md")));
        Assert.True(File.Exists(MemoryFile(here, "ok.md")));
        Assert.Equal(
            [("../escape.md", MemoryPullNoteKind.Refused), ("tampered.md", MemoryPullNoteKind.Refused)],
            Assert.Single(result.Folders).Notes.Select(n => (n.Path, n.Kind)));
    }

    [Fact]
    public async Task A_memory_folder_that_is_a_symbolic_link_is_never_written_through()
    {
        if (OperatingSystem.IsWindows())
            return;
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(folder, "memory"), elsewhere);
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "x"));

        var result = await Pull();

        Assert.NotNull(Assert.Single(result.Folders).Error);
        Assert.Empty(Directory.GetFiles(elsewhere));
        Assert.False(result.Complete);
    }

    [Fact]
    public async Task With_a_read_only_access_token_memory_is_pulled_but_never_pushed_and_no_machine_is_registered()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "x"));
        _session = SessionLookups.ReadOnlyToken(Registry);

        var pulled = await Pull();
        File.WriteAllText(MemoryFile(here, "mine.md"), "edited here");
        var pushed = await Push();

        Assert.Equal(SessionSyncFailure.None, pulled.Failure);
        Assert.Equal("x", File.ReadAllText(MemoryFile(here, "MEMORY.md")));
        Assert.Equal(SessionSyncFailure.ReadOnlyToken, pushed.Failure);
        Assert.Equal(0, _registry.MachineRegistrations);
    }

    [Fact]
    public async Task Pull_signed_out_fails_before_writing_anything()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "x"));
        _token = null;

        var result = await Pull();

        Assert.Equal(SessionSyncFailure.NotLoggedIn, result.Failure);
        Assert.False(File.Exists(MemoryFile(here, "MEMORY.md")));
    }

    [Theory]
    [InlineData("/home/me/src/protostar", "-home-me-src-protostar")]
    [InlineData(@"C:\Users\Blake\source\repos\protostar", "C--Users-Blake-source-repos-protostar")]
    [InlineData("/home/me/b-fac/.claude/worktrees/agent-1", "-home-me-b-fac--claude-worktrees-agent-1")]
    public void The_project_folder_name_is_the_path_with_every_non_alphanumeric_character_replaced(string directory, string expected) =>
        Assert.Equal(expected, _harness.ProjectFolderName(directory));

    // ── on a machine that keeps to a cluster ───────────────────────────────────────

    private ClusterFilter Keeping(Guid project) => new(
        new ChosenCluster(Guid.NewGuid(), "laptop", default, [new ChosenMember(ClusterItemKind.Project, project, "alpha")], [], []), [],
        _ =>
        {
            _clusterAsked++;
            return Task.FromResult<(RemoteCluster?, ClusterProblem?)>((new RemoteCluster { Name = "laptop", Projects = [new RemoteClusterMember(project, "alpha")] }, null));
        },
        (facts, cancellation) => _registry.ResolveProjectAsync(new Uri(Registry), "tok", Guid.Empty, facts, cancellation), _projects.Resolve);

    private int _clusterAsked;

    [Fact]
    public async Task Only_the_memory_of_a_member_project_is_pushed_and_pulled()
    {
        var (here, outside) = (Checkout("alpha"), Checkout("beta"));
        var alpha = _registry.RemoteProject("alpha", here, ("remote.md", "from elsewhere"));
        _registry.RemoteProject("beta", outside, ("remote.md", "not for here"));
        _registry.RemoteProject("gamma", "/src/gamma", ("remote.md", "no checkout, not in the cluster"));
        foreach (var checkout in new[] { here, outside })
            Memory(Project(checkout, checkout), "local.md", "x");

        var push = await Sut().PushAsync(new MemoryPushRequest(Registry, _root) { Cluster = Keeping(alpha) }, CancellationToken.None);
        var pull = await Sut().PullAsync(new MemoryPullRequest(Registry, _root, []) { Cluster = Keeping(alpha) }, CancellationToken.None);

        Assert.Equal(here, Assert.Single(_registry.Pushes).Facts.WorkingDirectory);
        Assert.Equal(here, Assert.Single(push.Folders).Directory);
        Assert.Equal(alpha, Assert.Single(_registry.ContentAsked));
        Assert.Empty(pull.NotHere);
        Assert.False(File.Exists(MemoryFile(outside, "remote.md")));
    }

    [Fact]
    public async Task A_hooks_push_with_nothing_new_does_not_ask_for_the_cluster()
    {
        var alpha = _registry.RemoteProject("alpha", "/src/alpha");
        Memory(Project("/src/alpha", "/src/alpha"), "local.md", "alpha");
        await Push();

        await Sut().PushAsync(new MemoryPushRequest(Registry, _root) { Cluster = Keeping(alpha) }, CancellationToken.None);

        Assert.Equal(0, _clusterAsked);
    }

    // ── fakes ──────────────────────────────────────────────────────────────────────

    // ── memories delete ─────────────────────────────────────────────────────────────

    private Task<MemoryDeleteStart> FindDelete(string path, string directory, bool allVersions = false) =>
        Sut().FindDeleteAsync(new MemoryDeleteRequest(Registry, _root, ".", path, allVersions, directory), CancellationToken.None);

    [Fact]
    public async Task A_delete_names_the_versions_and_this_machines_copy_and_leaves_the_copy_and_ledger_alone()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        await Pull();
        var ledgerBefore = Sut().Status(Registry, _root);

        var found = await FindDelete("port.md", here);
        var result = await Sut().DeleteAsync(found.Target!, CancellationToken.None);

        Assert.Equal((1, false), (found.Target!.Versions, found.Target.AlreadyDeleted));
        Assert.Equal([MemoryFile(here, "port.md")], found.Target.CopiesHere);
        Assert.Equal(("port.md", false), Assert.Single(_registry.Deletes));
        Assert.Equal((MemoryDeleteOutcome.Deleted, 1), (result.Outcome, result.Versions));
        Assert.Equal("port 1234", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.True(Sut().Status(Registry, _root).FullySynced);
        Assert.Equal(ledgerBefore.Folders.Sum(f => f.UpToDate), Sut().Status(Registry, _root).Folders.Sum(f => f.UpToDate));
    }

    [Fact]
    public async Task A_file_already_deleted_stops_before_any_question_unless_its_versions_are_to_be_erased()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        _registry.DeletedPaths.Add("port.md");

        var plain = await FindDelete("port.md", here);
        var erase = await FindDelete("port.md", here, allVersions: true);

        Assert.Equal(MemoryDeleteOutcome.AlreadyDone, plain.Stopped!.Outcome);
        Assert.True(erase.Target!.AlreadyDeleted);
        Assert.Empty(_registry.Deletes);
    }

    [Fact]
    public async Task Erasing_reports_how_many_versions_went()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("secret.md", "token"));

        var found = await FindDelete("secret.md", here, allVersions: true);
        var result = await Sut().DeleteAsync(found.Target!, CancellationToken.None);

        Assert.Equal((MemoryDeleteOutcome.Erased, 1), (result.Outcome, result.Versions));
        Assert.Equal(("secret.md", true), Assert.Single(_registry.Deletes));
        Assert.Empty(found.Target!.CopiesHere);
    }

    [Fact]
    public async Task Deleting_a_file_the_registry_does_not_have_changes_nothing()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));

        var found = await FindDelete("nope.md", here);

        Assert.Equal(MemoryDeleteOutcome.NotFound, found.Stopped!.Outcome);
        Assert.Contains("nope.md", found.Stopped.Detail);
        Assert.Empty(_registry.Deletes);
    }

    [Fact]
    public async Task A_delete_by_id_finds_the_file_wherever_it_is_filed_and_deletes_it_there()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var elsewhere = _registry.RemoteProject("beta", "/src/beta", ("port.md", "port 1234"));
        var id = _registry.IdOf(elsewhere, "port.md");
        WithFileIds();

        var found = await Sut().FindDeleteAsync(new MemoryDeleteRequest(Registry, _root, ".", "", false, here, id), CancellationToken.None);
        var result = await Sut().DeleteAsync(found.Target!, CancellationToken.None);

        Assert.Equal((elsewhere, "beta", "port.md"), (found.Target!.ProjectId, found.Target.ProjectName, found.Target.Request.Path));
        Assert.Equal(("port.md", false), Assert.Single(_registry.Deletes));
        Assert.Equal((MemoryDeleteOutcome.Deleted, "port.md"), (result.Outcome, result.Path));
    }

    [Fact]
    public async Task An_id_the_registry_has_no_file_by_deletes_nothing()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        WithFileIds();

        var found = await Sut().FindDeleteAsync(new MemoryDeleteRequest(Registry, _root, ".", "", false, here, Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(MemoryDeleteOutcome.NotFound, found.Stopped!.Outcome);
        Assert.Empty(_registry.Deletes);
    }

    [Fact]
    public async Task Naming_a_file_by_id_on_a_registry_without_ids_says_to_update_it()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var alpha = _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        _registry.Capabilities = [RegistryCapability.Memory, RegistryCapability.MemoryContent, RegistryCapability.MemoryWrite, RegistryCapability.MemoryDelete];

        var found = await Sut().FindDeleteAsync(new MemoryDeleteRequest(Registry, _root, ".", "", false, here, _registry.IdOf(alpha, "port.md")), CancellationToken.None);

        Assert.Equal(MemoryDeleteOutcome.Failed, found.Stopped!.Outcome);
        Assert.Contains("naming memory files by id", found.Stopped.Detail);
        Assert.Empty(_registry.Deletes);
    }

    private void WithFileIds() => _registry.Capabilities =
        [RegistryCapability.Memory, RegistryCapability.MemoryContent, RegistryCapability.MemoryWrite, RegistryCapability.MemoryDelete, RegistryCapability.MemoryFileIds];

    [Fact]
    public async Task A_push_the_registry_refuses_as_erased_is_reported_and_stays_not_backed_up()
    {
        var folder = Project("/src/alpha", "/src/alpha");
        Memory(folder, "secret.md", "token");
        _registry.Erased.Add("secret.md");

        var result = await Push();

        Assert.Equal(["secret.md"], Assert.Single(result.Folders).Erased);
        Assert.Equal(0, Assert.Single(result.Folders).Uploaded);
        Assert.Contains(MemoryPresenter.ProblemLines(result), line => line.Contains("erased from the registry", StringComparison.Ordinal));
        Assert.False(Sut().Status(Registry, _root).FullySynced);
    }

    // ── memories create and edit ────────────────────────────────────────────────────

    /// <summary>Runs a create or edit as the command does: start, then <paramref name="from"/> or the editor on the draft, then finish.</summary>
    private async Task<MemoryChangeResult> Change(string path, string directory, bool create = false, string? from = null, ITextEditor? editor = null)
    {
        var sut = Sut();
        var start = await sut.StartChangeAsync(new MemoryChangeRequest(Registry, _root, ".", path, create, directory), CancellationToken.None);
        if (start.Stopped is { } stopped)
            return stopped;

        _draft = start.Draft!.Path;
        if (from is not null)
            File.WriteAllText(_draft, from);
        else
            Assert.Null(editor!.Edit(_draft));
        return await sut.FinishChangeAsync(start.Draft, CancellationToken.None);
    }

    /// <summary>The draft the last <see cref="Change"/> made.</summary>
    private string? _draft;

    [Fact]
    public void A_stored_create_or_edit_ends_its_line_with_the_file_s_id()
    {
        var id = Guid.Parse("5d0e2a71-3c4b-4f6e-8a9d-1b2c3d4e5f60");
        var written = new MemoryChangeResult(MemoryChangeOutcome.Written, SessionSyncFailure.None, null, new Uri(Registry))
        {
            Path = "MEMORY.md", ProjectName = "github.com/example/alpha", Version = 3, Id = id,
        };

        var text = Rendered(() => MemoryChangePresenter.Render(written, create: false, new FakeCatalog(_harness)));
        var older = Rendered(() => MemoryChangePresenter.Render(written with { Id = null }, create: false, new FakeCatalog(_harness)));

        Assert.Contains($"Saved MEMORY.md in github.com/example/alpha as version 3. Its id is {id}.", text);
        Assert.Contains("as version 3." + Environment.NewLine, older);
    }

    [Fact]
    public async Task Edit_opens_the_stored_bytes_saves_the_change_on_its_base_and_brings_this_machines_copy_level()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var secret = "token " + "gh" + "p_" + "abcdefghijklmnopqrstuvwxyz0123456789";
        _registry.RemoteProject("alpha", here, ("deploy.md", secret));
        await Pull();
        var editor = new FakeEditor(text => text + "\nrotate it monthly");

        var result = await Change("deploy.md", here, editor: editor);
        _registry.Pushes.Clear();
        await Push();

        Assert.Equal(MemoryChangeOutcome.Written, result.Outcome);
        Assert.Equal(secret, editor.Opened);
        Assert.Equal(("deploy.md", secret + "\nrotate it monthly", (int?)1), Assert.Single(_registry.Writes));
        Assert.Equal(2, result.Version);
        Assert.Equal(secret + "\nrotate it monthly", File.ReadAllText(MemoryFile(here, "deploy.md")));
        Assert.Equal([MemoryFile(here, "deploy.md")], result.Updated);
        Assert.Empty(_registry.Pushes);
        Assert.False(Directory.Exists(Path.GetDirectoryName(_draft)));
    }

    [Fact]
    public async Task An_edit_that_changes_nothing_sends_nothing()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));

        var result = await Change("port.md", here, editor: new FakeEditor(text => text));

        Assert.Equal(MemoryChangeOutcome.NothingChanged, result.Outcome);
        Assert.Empty(_registry.Writes);
        Assert.False(Directory.Exists(Path.GetDirectoryName(_draft)));
    }

    [Fact]
    public async Task An_edit_from_a_version_that_moved_on_meanwhile_is_refused_and_the_edit_is_kept()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        await Pull();
        var editor = new FakeEditor(text =>
        {
            _registry.Change(project, "port.md", "port 4321, from the laptop", "laptop");
            return "port 5678, mine";
        });

        var result = await Change("port.md", here, editor: editor);

        Assert.Equal(MemoryChangeOutcome.Stale, result.Outcome);
        Assert.Equal(2, result.Version);
        Assert.Equal("port 5678, mine", File.ReadAllText(result.KeptAt!));
        Assert.Equal("port 1234", File.ReadAllText(MemoryFile(here, "port.md")));
        // The kept draft holds stored bytes, secrets included: only this user may open its folder.
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(result.KeptAt)!));
        Draft.Discard(result.KeptAt!);
    }

    [Fact]
    public async Task A_copy_here_with_changes_not_pushed_stops_the_edit_before_the_editor_opens()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        await Pull();
        Memory(folder, "port.md", "port 9999, not pushed");
        var editor = new FakeEditor(text => "anything");

        var result = await Change("port.md", here, editor: editor);

        Assert.Equal(MemoryChangeOutcome.LocalChanges, result.Outcome);
        Assert.Equal([MemoryFile(here, "port.md")], result.Blocked);
        Assert.Null(editor.Opened);
        Assert.Empty(_registry.Writes);
    }

    [Fact]
    public async Task Create_sends_no_base_and_writes_the_new_file_here_so_the_next_push_has_nothing_to_send()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "index"));
        await Pull();

        var result = await Change("notes/deploy.md", here, create: true, from: "deploy on fridays");
        _registry.Pushes.Clear();
        await Push();

        Assert.Equal(MemoryChangeOutcome.Written, result.Outcome);
        Assert.Equal(("notes/deploy.md", "deploy on fridays", (int?)null), Assert.Single(_registry.Writes));
        Assert.Equal(_registry.FileIds["notes/deploy.md"], result.Id);
        Assert.Equal("deploy on fridays", File.ReadAllText(MemoryFile(here, "notes/deploy.md")));
        Assert.Empty(_registry.Pushes);
    }

    [Fact]
    public async Task Creating_a_file_the_registry_has_is_refused()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));

        var result = await Change("port.md", here, create: true, from: "port 1");

        Assert.Equal(MemoryChangeOutcome.Exists, result.Outcome);
        Assert.Equal(1, result.Version);
        Assert.Equal("port 1", File.ReadAllText(result.KeptAt!));
        Draft.Discard(result.KeptAt!);
    }

    [Fact]
    public async Task An_edit_by_an_absorbed_id_edits_the_file_it_was_taken_into()
    {
        var here = Checkout("alpha");
        Project(here, here);
        var alpha = _registry.RemoteProject("alpha", here, ("MEMORY.md", "- index"));
        var absorbed = Guid.NewGuid();
        _registry.Absorbed[absorbed] = (alpha, "MEMORY.md");
        WithFileIds();
        var sut = Sut();

        var start = await sut.StartChangeAsync(new MemoryChangeRequest(Registry, _root, ".", "", false, here, absorbed), CancellationToken.None);
        File.WriteAllText(start.Draft!.Path, "- index\n- by id");
        var result = await sut.FinishChangeAsync(start.Draft, CancellationToken.None);

        Assert.Equal((alpha, "MEMORY.md"), (start.Draft.ProjectId, start.Draft.Request.Path));
        Assert.Equal((MemoryChangeOutcome.Written, 2), (result.Outcome, result.Version));
        Assert.Equal(("MEMORY.md", "- index\n- by id", (int?)1), Assert.Single(_registry.Writes));
    }

    [Fact]
    public async Task Editing_a_file_the_registry_does_not_have_says_to_create_it()
    {
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));

        var result = await Change("missing.md", here, from: "x");

        Assert.Equal(MemoryChangeOutcome.NotFound, result.Outcome);
        Assert.Contains("memories create missing.md", result.Detail);
    }

    [Fact]
    public async Task Editing_the_index_keeps_this_machines_pointers_to_its_conflict_copies()
    {
        var here = Checkout("alpha");
        var folder = Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("MEMORY.md", "- [Port](port.md): the port\n"), ("port.md", "v1"));
        await Pull();
        Memory(folder, "port.md", "mine");
        _registry.Change(project, "port.md", "theirs", "laptop");
        await Pull();
        await Push();

        var result = await Change("MEMORY.md", here, from: "- [Port](port.md): the port\n- [Build](build.md): how to build\n");

        Assert.Equal(MemoryChangeOutcome.Written, result.Outcome);
        var index = File.ReadAllLines(MemoryFile(here, "MEMORY.md"));
        Assert.StartsWith("- [Conflict: port.md", index[0]);
        Assert.Equal(["- [Port](port.md): the port", "- [Build](build.md): how to build"], index[1..]);
        Assert.Equal(MemoryChangeOutcome.NothingChanged, (await Change("MEMORY.md", here, from: "- [Port](port.md): the port\n- [Build](build.md): how to build\n")).Outcome);
    }

    /// <summary>An editor that replaces the file the way many do: writes a new file and renames it over the old one.</summary>
    // ── registry answers (cli#311) ──────────────────────────────────────────────

    private void AnswersRelations(bool listed) => _registry.Capabilities = listed
        ? [RegistryCapability.Memory, RegistryCapability.MemoryContent, RegistryCapability.MemoryBaseRelations]
        : [RegistryCapability.Memory, RegistryCapability.MemoryContent];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_registry_that_answers_relations_decides_how_a_copy_stands_and_an_older_one_leaves_it_to_the_cli(bool listed)
    {
        AnswersRelations(listed);
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        _registry.GiveIds(project);
        await Pull();
        _registry.Change(project, "port.md", "port 5678", "laptop");
        // The registry says the laptop's version was made without this machine's base, which the CLI's own rule would not.
        _registry.RelationOverrides["port.md"] = a => a with { Relation = MemoryRelation.Parallel };

        var result = await Pull();

        if (listed)
        {
            Assert.Equal("port 1234", File.ReadAllText(MemoryFile(here, "port.md")));
            Assert.Equal("port 5678", File.ReadAllText(MemoryFile(here, "port.from-laptop.md")));
            Assert.Equal(MemoryPullNoteKind.Conflicted, Assert.Single(Assert.Single(result.Folders).Notes).Kind);
            // The first pull had no ledger, so it asked nothing; the second asks once, about the copy the first took.
            var (asked, files) = Assert.Single(_registry.RelationsAsked);
            Assert.Equal(project, asked);
            Assert.Equal(new MemoryRelationQuestion("port.md", 1, _registry.IdOf(project, "port.md")), Assert.Single(files));
        }
        else
        {
            Assert.Equal("port 5678", File.ReadAllText(MemoryFile(here, "port.md")));
            Assert.Equal(1, Assert.Single(result.Folders).Updated);
            Assert.Empty(_registry.RelationsAsked);
        }
    }

    [Fact]
    public async Task With_relations_answered_a_parallel_version_conflicts_and_a_newer_one_fast_forwards_as_before()
    {
        AnswersRelations(listed: true);
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "mine, pushed"), ("deploy.md", "deploy v1"));
        await Pull();
        _registry.Change(project, "port.md", "the laptop's, never having seen mine", "laptop", parallel: true);
        _registry.Change(project, "deploy.md", "deploy v2", "laptop");

        var result = await Pull();

        Assert.Equal("mine, pushed", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.Equal("the laptop's, never having seen mine", File.ReadAllText(MemoryFile(here, "port.from-laptop.md")));
        Assert.Equal("deploy v2", File.ReadAllText(MemoryFile(here, "deploy.md")));
        Assert.Equal(1, Assert.Single(result.Folders).Updated);
        Assert.Equal(["deploy.md", "port.md"], Assert.Single(_registry.RelationsAsked).Files.Select(f => f.Path));
    }

    [Fact]
    public async Task With_relations_answered_a_pull_dates_what_came_down_and_a_pull_with_nothing_new_keeps_the_date()
    {
        // cli#326: status reads PulledAt to say what came down; the relations path (registry#133) must set it as the old one did.
        AnswersRelations(listed: true);
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        await Pull();
        var first = _ledger.All(new Uri(Registry)).Single(e => !e.Deleted).PulledAt;

        await Pull();
        var again = _ledger.All(new Uri(Registry)).Single(e => !e.Deleted).PulledAt;
        _registry.Change(project, "port.md", "port 5678", "laptop");
        await Pull();
        var updated = _ledger.All(new Uri(Registry)).Single(e => !e.Deleted).PulledAt;

        Assert.NotNull(first);
        Assert.Equal(first, again);
        Assert.True(updated > first);
    }

    [Fact]
    public async Task A_relations_request_that_fails_leaves_the_decision_to_the_cli()
    {
        AnswersRelations(listed: true);
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        await Pull();
        _registry.Change(project, "port.md", "port 5678", "laptop");
        _registry.RelationsFail = true;

        var result = await Pull();

        Assert.Equal("port 5678", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.Equal(1, Assert.Single(result.Folders).Updated);
        Assert.Single(_registry.RelationsAsked);
    }

    [Fact]
    public async Task An_answer_about_another_version_than_the_one_downloaded_is_not_used()
    {
        AnswersRelations(listed: true);
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "port 1234"));
        await Pull();
        _registry.Change(project, "port.md", "port 5678", "laptop");
        // As if a push landed between the download and the question: the answer is about version 3.
        _registry.RelationOverrides["port.md"] = a => a with { Relation = MemoryRelation.Parallel, CurrentVersion = 3 };

        var result = await Pull();

        Assert.Equal("port 5678", File.ReadAllText(MemoryFile(here, "port.md")));
        Assert.Equal(1, Assert.Single(result.Folders).Updated);
    }

    [Fact]
    public async Task A_copy_deleted_here_is_not_brought_back_when_the_registry_answers_it_deleted_everywhere()
    {
        AnswersRelations(listed: true);
        var here = Checkout("alpha");
        Project(here, here);
        var project = _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        await Pull();
        File.Delete(MemoryFile(here, "port.md"));
        _registry.Change(project, "port.md", "v2 from the laptop", "laptop");
        _registry.RelationOverrides["port.md"] = a => a with { DeletedEverywhere = true };

        var result = await Pull();

        Assert.False(File.Exists(MemoryFile(here, "port.md")));
        Assert.Equal(MemoryPullNoteKind.DeletedHere, Assert.Single(Assert.Single(result.Folders).Notes).Kind);
    }

    [Fact]
    public async Task A_ledger_of_more_than_a_thousand_copies_is_asked_about_in_requests_of_a_thousand()
    {
        AnswersRelations(listed: true);
        var here = Checkout("alpha");
        var folder = Project(here, here);
        _registry.RemoteProject("alpha", here, ("port.md", "v1"));
        await Pull();
        var root = Path.Combine(folder, "memory");
        var entries = new Dictionary<string, MemoryLedgerEntry>(_ledger.Get(new Uri(Registry), root), StringComparer.Ordinal);
        for (var i = 0; i < 1000; i++)
            entries[$"gone/{i:D4}.md"] = new MemoryLedgerEntry("00", 1, DateTimeOffset.UnixEpoch, 1, DateTimeOffset.UnixEpoch, Deleted: true);
        _ledger.Save(new Uri(Registry), root, entries);

        await Pull();

        Assert.Equal([1000, 1], _registry.RelationsAsked.Select(r => r.Files.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_starts_from_the_registrys_template_when_it_lists_one_and_from_an_empty_file_otherwise(bool listed)
    {
        _registry.Capabilities = listed
            ? [RegistryCapability.Memory, RegistryCapability.MemoryContent, RegistryCapability.MemoryWrite, RegistryCapability.MemoryTemplate]
            : [RegistryCapability.Memory, RegistryCapability.MemoryContent, RegistryCapability.MemoryWrite];
        _registry.TemplateText = "# A new note\n";
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "index"));
        await Pull();

        string? started = null;
        var result = await Change("notes/deploy.md", here, create: true, editor: new FakeEditor(text =>
        {
            started = text;
            return text + "deploy on fridays";
        }));

        Assert.Equal(MemoryChangeOutcome.Written, result.Outcome);
        Assert.Equal(listed ? "# A new note\n" : "", started);
        Assert.Equal(listed ? ["notes/deploy.md"] : [], _registry.TemplatesAsked);
    }

    [Fact]
    public async Task Create_stops_with_the_registrys_words_when_it_refuses_the_path_for_a_template()
    {
        _registry.Capabilities = [RegistryCapability.Memory, RegistryCapability.MemoryContent, RegistryCapability.MemoryWrite, RegistryCapability.MemoryTemplate];
        _registry.TemplateText = null;
        var here = Checkout("alpha");
        Project(here, here);
        _registry.RemoteProject("alpha", here, ("MEMORY.md", "index"));

        var result = await Change("notes/deploy.md", here, create: true, from: "never written");

        Assert.Equal(MemoryChangeOutcome.Failed, result.Outcome);
        Assert.Equal(SessionSyncFailure.None, result.Failure);
        Assert.StartsWith("path is required", result.Detail);
        Assert.Empty(_registry.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_push_sizes_its_requests_by_the_registrys_limits_when_it_lists_them(bool listed)
    {
        _registry.Capabilities = listed ? [RegistryCapability.Memory, RegistryCapability.MetaLimits] : [RegistryCapability.Memory];
        _registry.Limits = new RegistryMetaLimits { MemoryFileBytes = 1024, MemoryFilesPerRequest = 2, MemoryRequestBytes = 36_001_109 };
        var alpha = Project("/src/alpha", "/src/alpha");
        Memory(alpha, "a.md", "a");
        Memory(alpha, "b.md", "b");
        Memory(alpha, "c.md", "c");
        Memory(alpha, "big.md", new string('x', 2000));

        var result = await Push();

        var folder = Assert.Single(result.Folders);
        if (listed)
        {
            Assert.Equal([2, 1], _registry.Pushes.Select(p => p.Files.Count));
            var oversized = Assert.Single(folder.Oversized);
            Assert.Equal(("big.md", 1024), (oversized.Path, oversized.Limit));
        }
        else
        {
            Assert.Equal([4], _registry.Pushes.Select(p => p.Files.Count));
            Assert.Empty(folder.Oversized);
        }
    }

    [Fact]
    public void Limits_come_from_meta_only_when_it_lists_them_and_the_batch_budget_fits_the_registrys_largest_body()
    {
        var limits = new RegistryMetaLimits
        {
            MemoryFileBytes = 1024, MemoryFilesPerRequest = 7, MemoryRequestBytes = 4L * 1024 * 1024, TranscriptKeyPrefixMinLength = 6,
        };

        Assert.Equal(RegistryLimits.Fallback, RegistryLimits.Of(new RegistryMeta { ApiMajors = [1], Capabilities = [], Limits = limits }));
        Assert.Equal(RegistryLimits.Fallback, RegistryLimits.Of(new RegistryMeta { ApiMajors = [1], Capabilities = [RegistryCapability.MetaLimits] }));
        Assert.Equal(
            new RegistryLimits(1024, 7, 2L * 1024 * 1024, 6),
            RegistryLimits.Of(new RegistryMeta { ApiMajors = [1], Capabilities = [RegistryCapability.MetaLimits], Limits = limits }));
        Assert.Equal(
            RegistryLimits.BatchBudget,
            RegistryLimits.Of(new RegistryMeta
            {
                ApiMajors = [1], Capabilities = [RegistryCapability.MetaLimits], Limits = new RegistryMetaLimits { MemoryRequestBytes = 36_001_109 },
            }).MemoryBytesPerRequest);
        Assert.Equal((256 * 1024, 100, 8L * 1024 * 1024, 4), (RegistryLimits.Fallback.MemoryFileBytes, RegistryLimits.Fallback.MemoryFilesPerRequest,
            RegistryLimits.Fallback.MemoryBytesPerRequest, RegistryLimits.Fallback.TranscriptKeyPrefixMinLength));
    }

    private sealed class FakeEditor(Func<string, string> edit) : ITextEditor
    {
        public string? Opened { get; private set; }

        public string? Edit(string file)
        {
            Opened = File.ReadAllText(file);
            var replacement = file + ".new";
            File.WriteAllText(replacement, edit(Opened));
            File.Move(replacement, file, overwrite: true);
            return null;
        }
    }

    private sealed class FakeRegistry : IRegistryApi, ITranscriptApi, IMemoryApi, IProjectApi
    {
        private readonly Dictionary<(string Folder, string Path), (List<string> Versions, bool Deleted)> _files = [];
        private readonly Dictionary<Guid, (string Name, List<RemoteMemoryFile> Files)> _remote = [];
        private readonly Dictionary<string, Guid> _folders = new(StringComparer.Ordinal);

        public List<Guid> ContentAsked { get; } = [];

        /// <summary>What <c>/v1/meta</c> lists; <c>null</c> for a registry from before the list.</summary>
        public string[]? Capabilities { get; set; }

        /// <summary>Each report of a pull: the project, the checkout's facts, and the files with their versions.</summary>
        public List<(Guid Project, ProjectFacts Facts, List<(string Path, int Version)> Files)> PulledReports { get; } = [];

        public Task<ApiResult<bool>> RecordPulledMemoryAsync(
            Uri registry, string accessToken, Guid machineId, Guid projectId, ProjectFacts facts, IReadOnlyList<PulledMemoryFile> files,
            CancellationToken cancellationToken)
        {
            Calls++;
            PulledReports.Add((projectId, facts, [.. files.Select(f => (f.Path, f.Version))]));
            return Task.FromResult(ApiResult<bool>.Success(true));
        }

        /// <summary>A project with memory whose checkouts resolve by <paramref name="folder"/> (their main worktree).</summary>
        public Guid RemoteProject(string name, string folder, params (string Path, string Text)[] files)
        {
            var id = Guid.NewGuid();
            _remote[id] = (name, [.. files.Select(f =>
            {
                var bytes = Encoding.UTF8.GetBytes(f.Text);
                return new RemoteMemoryFile { Path = f.Path, Version = 1, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Content = bytes };
            })]);
            _folders[folder] = id;
            return id;
        }

        public void SameProject(string folder, Guid project) => _folders[folder] = project;

        /// <summary>Gives every file of <paramref name="project"/> its id, as a registry with <c>memory-file-ids</c> answers it.</summary>
        public void GiveIds(Guid project)
        {
            foreach (var file in _remote[project].Files.ToList())
                Replace(project, file.Path, f => f with { Id = IdOf(project, f.Path) });
        }

        /// <summary>
        /// Makes the file at <paramref name="path"/> another file, as when a link merges this folder's file into the target's
        /// (registry#160): a new id, and <paramref name="text"/> as its version 2, edited from its own version 1.
        /// </summary>
        public void Merged(Guid project, string path, string text, string machine)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            _ids[(project, path)] = Guid.NewGuid();
            Replace(project, path, f => new RemoteMemoryFile
            {
                Id = _ids[(project, path)], Path = path, Version = 2, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Content = bytes,
                MachineId = Guid.NewGuid(), MachineName = machine,
                History = [new RemoteMemoryVersionBase { Version = 1 }, new RemoteMemoryVersionBase { Version = 2, Base = 1 }],
            });
        }

        /// <summary>Makes an earlier version, <paramref name="text"/> as <paramref name="version"/>, current again, as when the copy holding the newest is deleted.</summary>
        public void Revert(Guid project, string path, string text, int version)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            Replace(project, path, f => f with { Version = version, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Content = bytes });
        }

        public void MarkDeleted(Guid project, string path, string machine, bool everywhere, Guid machineId = default, string folder = "/laptop/repo") =>
            Replace(project, path, f => f with { DeletedEverywhere = everywhere, DeletedOn = [new RemoteMemoryCopy { MachineId = machineId, MachineName = machine, Folder = folder }] });

        /// <summary>
        /// Makes <paramref name="text"/>, sent by <paramref name="machine"/>, the file's current version: the next number,
        /// edited from the current one, or with no base when <paramref name="parallel"/>.
        /// </summary>
        public void Change(Guid project, string path, string text, string machine, bool parallel = false)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var files = _remote[project].Files;
            var index = files.FindIndex(f => f.Path == path);
            var current = files[index];
            var history = current.History.Count > 0 ? current.History : [new RemoteMemoryVersionBase { Version = current.Version }];
            files[index] = new RemoteMemoryFile
            {
                Path = path, Version = current.Version + 1, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Content = bytes,
                MachineId = Guid.NewGuid(), MachineName = machine,
                History = [.. history, new RemoteMemoryVersionBase { Version = current.Version + 1, Base = parallel ? null : current.Version }],
            };
        }

        public void Tamper(Guid project, string path) => Replace(project, path, f => f with { Content = [.. f.Content, (byte)'!'] });

        private void Replace(Guid project, string path, Func<RemoteMemoryFile, RemoteMemoryFile> change)
        {
            var files = _remote[project].Files;
            var index = files.FindIndex(f => f.Path == path);
            files[index] = change(files[index]);
        }

        private readonly HashSet<string> _standInNames = [];

        public void MarkStandIn(string name) => _standInNames.Add(name);

        public Task<ApiResult<IReadOnlyList<RemoteMemoryProject>>> ListMemoryProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(ApiResult<IReadOnlyList<RemoteMemoryProject>>.Success(
                [.. _remote.Select(r => new RemoteMemoryProject
                {
                    ProjectId = r.Key, ProjectName = r.Value.Name, Files = r.Value.Files.Count, StandIn = _standInNames.Contains(r.Value.Name),
                })]));
        }

        public Task<ApiResult<RemoteMemoryContent>> GetMemoryContentAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken)
        {
            Calls++;
            ContentAsked.Add(projectId);
            var (name, files) = _remote[projectId];
            return Task.FromResult(ApiResult<RemoteMemoryContent>.Success(new RemoteMemoryContent { ProjectId = projectId, ProjectName = name, Files = files }));
        }

        /// <summary>Each relations request: the project and the copies asked about.</summary>
        public List<(Guid Project, List<MemoryRelationQuestion> Files)> RelationsAsked { get; } = [];

        /// <summary>Changes to the answer for a path, to tell the registry's answer from the CLI's own rule.</summary>
        public Dictionary<string, Func<MemoryRelationAnswer, MemoryRelationAnswer>> RelationOverrides { get; } = new(StringComparer.Ordinal);

        public bool RelationsFail { get; set; }

        public string? TemplateText { get; set; } = "";

        public List<string> TemplatesAsked { get; } = [];

        // As the registry (registry#133): each copy's base followed back against the current version's, in the order asked.
        public Task<ApiResult<IReadOnlyList<MemoryRelationAnswer>>> GetMemoryRelationsAsync(
            Uri registry, string accessToken, Guid projectId, IReadOnlyList<MemoryRelationQuestion> files, CancellationToken cancellationToken)
        {
            Calls++;
            RelationsAsked.Add((projectId, [.. files]));
            if (RelationsFail)
                return Task.FromResult(ApiResult<IReadOnlyList<MemoryRelationAnswer>>.Fail("The registry is down."));
            var remote = _remote[projectId].Files;
            return Task.FromResult(ApiResult<IReadOnlyList<MemoryRelationAnswer>>.Success([.. files.Select(q =>
            {
                var answer = RelationOf(remote.FirstOrDefault(f => f.Path == q.Path), q);
                return RelationOverrides.TryGetValue(q.Path, out var change) ? change(answer) : answer;
            })]));
        }

        private static MemoryRelationAnswer RelationOf(RemoteMemoryFile? file, MemoryRelationQuestion copy)
        {
            if (file is null)
                return new MemoryRelationAnswer { Path = copy.Path, Relation = MemoryRelation.NotInRegistry };
            var bases = file.History.ToDictionary(h => h.Version, h => h.Base);
            var relation = copy.Id is { } synced && file.Id is { } id && synced != id ? MemoryRelation.Parallel
                : copy.BaseVersion == 0 ? MemoryRelation.Parallel
                : file.Version == copy.BaseVersion ? MemoryRelation.Unchanged
                : file.History.Count == 0 ? (file.Version > copy.BaseVersion ? MemoryRelation.BuildsOn : MemoryRelation.Older)
                : Ancestors(file.Version).Contains(copy.BaseVersion) ? MemoryRelation.BuildsOn
                : Ancestors(copy.BaseVersion).Contains(file.Version) ? MemoryRelation.Older
                : MemoryRelation.Parallel;
            return new MemoryRelationAnswer
            {
                Path = copy.Path, Id = file.Id, Relation = relation, CurrentVersion = file.Version, DeletedEverywhere = file.DeletedEverywhere,
            };

            HashSet<int> Ancestors(int version)
            {
                var found = new HashSet<int>();
                while (bases.GetValueOrDefault(version) is { } parent && found.Add(parent))
                    version = parent;
                return found;
            }
        }

        public Task<ApiResult<string>> GetMemoryTemplateAsync(Uri registry, string accessToken, string path, CancellationToken cancellationToken)
        {
            Calls++;
            TemplatesAsked.Add(path);
            return Task.FromResult(TemplateText is { } text
                ? ApiResult<string>.Success(text)
                : ApiResult<string>.RefusedRequest("path is required: a relative path of at most 500 characters, with / separators."));
        }

        /// <summary>The <c>limits</c> <c>/v1/meta</c> sends; <c>null</c> for none.</summary>
        public RegistryMetaLimits? Limits { get; set; }

        // A pull never reads redacted memory; only protostar mcp and memories show do.
        public Task<ApiResult<RemoteMemoryContent>> GetRedactedMemoryContentAsync(
            Uri registry, string accessToken, Guid projectId, string? path, int? version, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A pull must read the stored bytes, never redacted memory.");

        private readonly Dictionary<(Guid Project, string Path), Guid> _ids = [];

        /// <summary>The id of the project's file at <paramref name="path"/>, made the first time it is asked for, as the registry's never changes.</summary>
        public Guid IdOf(Guid project, string path) =>
            _ids.TryGetValue((project, path), out var id) ? id : _ids[(project, path)] = Guid.NewGuid();

        /// <summary>Ids that once named another file and now find this one, as a stand-in's absorbed file's id does.</summary>
        public Dictionary<Guid, (Guid Project, string Path)> Absorbed { get; } = [];

        public Task<ApiResult<RemoteMemoryFileLocation>> LocateMemoryFileAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken)
        {
            Calls++;
            var found = _ids.Where(i => i.Value == id).Select(i => ((Guid, string)?)i.Key).FirstOrDefault()
                ?? (Absorbed.TryGetValue(id, out var absorbed) ? absorbed : null);
            return Task.FromResult(found is { } at
                ? ApiResult<RemoteMemoryFileLocation>.Success(new RemoteMemoryFileLocation
                {
                    Id = IdOf(at.Item1, at.Item2), ProjectId = at.Item1, ProjectName = _remote[at.Item1].Name, Path = at.Item2,
                })
                : ApiResult<RemoteMemoryFileLocation>.UnknownMemory($"No memory file {id}."));
        }

        // Only memories list asks for it (MemoryBrowseTests).
        public Task<ApiResult<RemoteMemoryProjectFiles>> ListMemoryFilesAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken)
        {
            Calls++;
            var (name, files) = _remote[projectId];
            return Task.FromResult(ApiResult<RemoteMemoryProjectFiles>.Success(new RemoteMemoryProjectFiles
            {
                ProjectId = projectId,
                ProjectName = name,
                Files = [.. files.Select(f => new RemoteMemoryListedFile
                {
                    Id = IdOf(projectId, f.Path),
                    Path = f.Path,
                    Versions = Erased.Contains(f.Path) ? [] : [.. Enumerable.Range(1, f.Version).Select(v => new RemoteMemoryVersion { Version = v })],
                    DeletedAt = DeletedPaths.Contains(f.Path) || Erased.Contains(f.Path) ? DateTimeOffset.UnixEpoch : null,
                    Erased = Erased.Contains(f.Path),
                })],
            }));
        }

        // As the registry (registry#161): the file keeps its id; a path in use is refused unless merged, which keeps the other's id.
        public Task<ApiResult<MemoryMoveAnswer>> MoveMemoryFileAsync(
            Uri registry, string accessToken, Guid id, string project, string? path, bool merge, CancellationToken cancellationToken)
        {
            Calls++;
            if (_ids.Where(i => i.Value == id).Select(i => ((Guid Project, string Path)?)i.Key).FirstOrDefault() is not { } from)
                return Task.FromResult(ApiResult<MemoryMoveAnswer>.UnknownMemory($"No memory file {id}."));
            if (_remote.Where(r => r.Key.ToString() == project || r.Value.Name == project).Select(r => (Guid?)r.Key).FirstOrDefault() is not { } to)
                return Task.FromResult(ApiResult<MemoryMoveAnswer>.UnknownMemory($"No project '{project}'."));

            var target = path ?? from.Path;
            var file = _remote[from.Project].Files.Single(f => f.Path == from.Path);
            var origin = new MemoryMoveOrigin { ProjectId = from.Project, ProjectName = _remote[from.Project].Name, Path = from.Path };
            var there = _remote[to].Files.FirstOrDefault(f => f.Path == target);
            if (there is not null && !merge)
                return Task.FromResult(ApiResult<MemoryMoveAnswer>.Success(new MemoryMoveAnswer { TakenBy = IdOf(to, target), Reason = $"{target} is taken." }));

            _remote[from.Project].Files.Remove(file);
            _ids.Remove(from);
            if (there is null)
            {
                _remote[to].Files.Add(file with { Path = target, Id = id });
                _ids[(to, target)] = id;
            }
            else
            {
                Absorbed[id] = (to, target);
            }

            return Task.FromResult(ApiResult<MemoryMoveAnswer>.Success(new MemoryMoveAnswer
            {
                Id = IdOf(to, target), From = origin, ProjectId = to, ProjectName = _remote[to].Name, Path = target, Merged = there is not null,
            }));
        }

        /// <summary>Each delete sent: the path and whether every version was to go.</summary>
        public List<(string Path, bool AllVersions)> Deletes { get; } = [];

        /// <summary>Paths deleted from the registry, their versions kept.</summary>
        public HashSet<string> DeletedPaths { get; } = new(StringComparer.Ordinal);

        /// <summary>Paths erased from the registry: a push of one answers <c>erased</c>.</summary>
        public HashSet<string> Erased { get; } = new(StringComparer.Ordinal);

        // As the registry: a delete keeps the versions, an erase drops them, and a second one changes nothing.
        public Task<ApiResult<MemoryDeleteAnswer>> DeleteMemoryFileAsync(
            Uri registry, string accessToken, Guid projectId, string path, bool allVersions, CancellationToken cancellationToken)
        {
            Calls++;
            Deletes.Add((path, allVersions));
            if (_remote[projectId].Files.FirstOrDefault(f => f.Path == path) is not { } file)
                return Task.FromResult(ApiResult<MemoryDeleteAnswer>.UnknownMemory($"No memory file {path}."));
            var change = allVersions ? (Erased.Add(path) ? "erased" : "unchanged") : (DeletedPaths.Add(path) ? "deleted" : "unchanged");
            return Task.FromResult(ApiResult<MemoryDeleteAnswer>.Success(new MemoryDeleteAnswer { Change = change, Versions = file.Version }));
        }

        public Task<ApiResult<RemoteProject>> ResolveProjectAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken)
        {
            Calls++;
            var folder = facts.MainWorktree ?? facts.Directory;
            return Task.FromResult(ApiResult<RemoteProject>.Success(
                new RemoteProject { ProjectId = _folders.TryGetValue(folder, out var id) ? id : null, Folder = folder }));
        }

        public Task<ApiResult<ProjectLinkChange>> LinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, string project, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectLinkChange>> UnlinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<RemoteProjectListing>>> ListProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectRename>> RenameProjectAsync(Uri registry, string accessToken, string project, string name, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public int Calls { get; set; }
        public int MachineRegistrations { get; private set; }
        public bool ForgetMachineOnce { get; set; }
        public List<(ProjectFacts Facts, List<string> Files, List<string> Deleted)> Pushes { get; } = [];

        /// <summary>The text last sent for each path.</summary>
        public Dictionary<string, string> Sent { get; } = [];

        /// <summary>The base version last sent for each path.</summary>
        public Dictionary<string, int?> SentBase { get; } = [];

        /// <summary>The id each pushed file was last synced as, sent with its base.</summary>
        public Dictionary<string, Guid?> SentId { get; } = [];

        /// <summary>When each pushed file was written, as last sent (registry#227).</summary>
        public Dictionary<string, DateTimeOffset?> SentWrittenAt { get; } = [];

        public int Versions(string folder, string path) => _files[(folder, path)].Versions.Count;

        public bool IsDeleted(string folder, string path) => _files[(folder, path)].Deleted;

        /// <summary>Each push that named a harness folder, with whether it carried facts (placing it) or not (its stand-in).</summary>
        public List<(MemoryHarnessFolder Folder, bool Placing, List<string> Files)> HarnessFolderPushes { get; } = [];

        // As the registry: a folder pushed by name alone goes to its stand-in; pushed with facts as well, the stand-in's files are
        // moved to the facts' folder, keeping their versions (no other machine pushed there in these tests, so no clash).
        private readonly Dictionary<string, Guid> _standIns = new(StringComparer.Ordinal);

        public Task<ApiResult<MemoryPushResponse>> PushMemoryAsync(
            Uri registry, string accessToken, Guid machineId, ProjectFacts? facts, IReadOnlyList<MemoryUpload> files, IReadOnlyList<string> deleted,
            MemoryHarnessFolder? harnessFolder, CancellationToken cancellationToken)
        {
            Calls++;
            if (ForgetMachineOnce)
            {
                ForgetMachineOnce = false;
                return Task.FromResult(ApiResult<MemoryPushResponse>.UnknownMachine("Machine is not registered."));
            }

            if (harnessFolder is not null)
                HarnessFolderPushes.Add((harnessFolder, facts is not null, files.Select(f => f.Path).ToList()));
            if (facts is null)
                return Task.FromResult(StandInPush(harnessFolder!, files));
            if (harnessFolder is not null && _standIns.Remove(harnessFolder.Name))
            {
                foreach (var moved in _files.Where(f => f.Key.Folder == harnessFolder.Name).ToList())
                {
                    _files.Remove(moved.Key);
                    _files[(facts.MainWorktree ?? facts.Directory, moved.Key.Path)] = moved.Value;
                }
            }

            Pushes.Add((facts, files.Select(f => f.Path).ToList(), deleted.ToList()));
            var folder = facts.MainWorktree ?? facts.Directory;
            var outcomes = new List<MemoryFileOutcome>();
            foreach (var file in files)
            {
                if (Erased.Contains(file.Path))
                {
                    outcomes.Add(new MemoryFileOutcome { Path = file.Path, Change = "erased" });
                    continue;
                }

                Sent[file.Path] = Encoding.UTF8.GetString(file.Content);
                SentBase[file.Path] = file.BaseVersion;
                SentId[file.Path] = file.Id;
                SentWrittenAt[file.Path] = file.WrittenAt;
                var hash = Convert.ToHexString(SHA256.HashData(file.Content));
                var (versions, _) = _files.GetValueOrDefault((folder, file.Path), ([], false));
                var change = versions.Count == 0 ? "created" : versions.Contains(hash) ? "unchanged" : "versioned";
                if (!versions.Contains(hash))
                    versions.Add(hash);
                _files[(folder, file.Path)] = (versions, false);
                outcomes.Add(new MemoryFileOutcome { Path = file.Path, Change = change, Version = versions.IndexOf(hash) + 1 });
            }

            foreach (var path in deleted)
            {
                if (!_files.TryGetValue((folder, path), out var known))
                {
                    outcomes.Add(new MemoryFileOutcome { Path = path, Change = "unknown" });
                    continue;
                }

                _files[(folder, path)] = (known.Versions, true);
                outcomes.Add(new MemoryFileOutcome { Path = path, Change = known.Deleted ? "unchanged" : "markedDeleted", Version = known.Versions.Count });
            }

            return Task.FromResult(ApiResult<MemoryPushResponse>.Success(
                new MemoryPushResponse { ProjectId = Guid.NewGuid(), ProjectName = Path.GetFileName(folder), Folder = folder, Files = outcomes }));
        }

        private ApiResult<MemoryPushResponse> StandInPush(MemoryHarnessFolder folder, IReadOnlyList<MemoryUpload> files)
        {
            if (!_standIns.TryGetValue(folder.Name, out var id))
                _standIns[folder.Name] = id = Guid.NewGuid();
            var outcomes = new List<MemoryFileOutcome>();
            foreach (var file in files)
            {
                var hash = Convert.ToHexString(SHA256.HashData(file.Content));
                var (versions, _) = _files.GetValueOrDefault((folder.Name, file.Path), ([], false));
                var change = versions.Count == 0 ? "created" : versions.Contains(hash) ? "unchanged" : "versioned";
                if (!versions.Contains(hash))
                    versions.Add(hash);
                _files[(folder.Name, file.Path)] = (versions, false);
                outcomes.Add(new MemoryFileOutcome { Path = file.Path, Change = change, Version = versions.IndexOf(hash) + 1 });
            }

            return ApiResult<MemoryPushResponse>.Success(new MemoryPushResponse
            {
                ProjectId = id, ProjectName = folder.Name.TrimStart('-') + " (folder not found)", Folder = folder.Name, Files = outcomes,
            });
        }

        /// <summary>Every write a create or edit sent: path, content and base.</summary>
        public List<(string Path, string Text, int? Base)> Writes { get; } = [];

        /// <summary>The id the registry gives each path it has written, kept across versions as the registry keeps it.</summary>
        public Dictionary<string, Guid> FileIds { get; } = [];

        public Task<ApiResult<RemoteMemoryFile>> GetMemoryFileAsync(Uri registry, string accessToken, Guid projectId, string path, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_remote[projectId].Files.FirstOrDefault(f => f.Path == path) is { } file
                ? ApiResult<RemoteMemoryFile>.Success(file)
                : ApiResult<RemoteMemoryFile>.UnknownMemory($"No memory file {path}."));
        }

        // As the registry: a create of a path in use and an edit from an old base are refused with the current version.
        public Task<ApiResult<MemoryWriteAnswer>> WriteMemoryFileAsync(
            Uri registry, string accessToken, Guid machineId, Guid projectId, string path, byte[] content, int? baseVersion, CancellationToken cancellationToken)
        {
            Calls++;
            Writes.Add((path, Encoding.UTF8.GetString(content), baseVersion));
            var files = _remote[projectId].Files;
            var index = files.FindIndex(f => f.Path == path);
            if (index < 0 && baseVersion is not null)
                return Task.FromResult(ApiResult<MemoryWriteAnswer>.UnknownMemory($"No memory file {path} to edit."));
            if (index >= 0 && baseVersion is null)
                return Task.FromResult(ApiResult<MemoryWriteAnswer>.Success(new MemoryWriteAnswer(MemoryWriteRefusal.Exists, files[index].Version, null, "exists")));
            if (index >= 0 && baseVersion != files[index].Version)
                return Task.FromResult(ApiResult<MemoryWriteAnswer>.Success(new MemoryWriteAnswer(MemoryWriteRefusal.Stale, files[index].Version, null, "stale")));

            var sha = Convert.ToHexString(SHA256.HashData(content));
            if (index >= 0 && files[index].Sha256 == sha)
                return Task.FromResult(ApiResult<MemoryWriteAnswer>.Success(new MemoryWriteAnswer(MemoryWriteRefusal.None, files[index].Version, "unchanged")));
            var version = index < 0 ? 1 : files[index].Version + 1;
            var history = index < 0 ? [] : files[index].History.Count > 0 ? files[index].History : [new RemoteMemoryVersionBase { Version = files[index].Version }];
            var written = new RemoteMemoryFile
            {
                Path = path, Version = version, Sha256 = sha, Content = content, MachineId = machineId, MachineName = "test",
                History = [.. history, new RemoteMemoryVersionBase { Version = version, Base = baseVersion }],
            };
            if (index < 0)
                files.Add(written);
            else
                files[index] = written;
            return Task.FromResult(ApiResult<MemoryWriteAnswer>.Success(new MemoryWriteAnswer(MemoryWriteRefusal.None, version, index < 0 ? "created" : "versioned",
                Id: FileIds.TryGetValue(path, out var fileId) ? fileId : FileIds[path] = Guid.NewGuid())));
        }

        public Task<RegistryMeta?> GetMetaAsync(Uri registry, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<RegistryMeta?>(new RegistryMeta { ApiMajors = [1], Capabilities = Capabilities, Limits = Limits });
        }

        public Task<ApiResult<IReadOnlyList<RemoteMachine>>> ListMachinesAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<bool>> RegisterMachineAsync(Uri registry, string accessToken, Guid id, string name, string operatingSystem, CancellationToken cancellationToken)
        {
            Calls++;
            MachineRegistrations++;
            return Task.FromResult(ApiResult<bool>.Success(true));
        }

        public Task<ApiResult<TranscriptPosition>> RegisterTranscriptAsync(
            Uri registry, string accessToken, LocalTranscript transcript, Guid machineId, ProjectFacts? project, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AppendResult> AppendAsync(
            Uri registry, string accessToken, string harness, string key, int revision, long offset, Guid machineId, ReadOnlyMemory<byte> chunk, ChunkEncoding encoding, bool sessionEnded, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<TranscriptLookup>>> LookupAsync(
            Uri registry, string accessToken, IReadOnlyList<LocalTranscript> transcripts, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<bool>> EndedAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ApiResult<bool>> DeleteAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<TranscriptDetail>> GetAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<TranscriptDetail>> GetByIdAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<SessionSkill>>> GetSkillsAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<SessionAgent>>> GetAgentsAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<Stream>> OpenRedactedContentAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<RemoteTranscript>>> ListAsync(Uri registry, string accessToken, TranscriptListQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SkillPushOutcome> PushSkillAsync(
            Uri registry, string accessToken, string name, IReadOnlyList<SkillUploadFile> files, SkillProject? project, int? baseVersion, Guid machineId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<RegistrySkillList> ListSkillsAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<RegistrySkillDownload> GetSkillFilesAsync(Uri registry, string accessToken, string name, Guid? projectId, int? version, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<string>> RenameSkillAsync(Uri registry, string accessToken, string name, Guid? projectId, string newName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<bool>> DeleteSkillAsync(Uri registry, string accessToken, string name, Guid? projectId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProjects : IProjectFactsResolver
    {
        private readonly Dictionary<string, ProjectFacts> _git = [];

        public List<string> Asked { get; } = [];

        /// <summary>Makes <paramref name="directory"/> a git checkout whose main worktree is <paramref name="main"/>, of the repo whose root commit is <paramref name="root"/>.</summary>
        public void Worktree(string directory, string main, char root = 'a') =>
            _git[directory] = new ProjectFacts(directory, directory, true, false, new string(root, 40), [new string(root, 40)], "main", [], directory, main, "");

        /// <summary>Makes <paramref name="directory"/> a folder outside git again.</summary>
        public void NotGit(string directory) => _git.Remove(directory);

        public ProjectFacts Resolve(string workingDirectory)
        {
            Asked.Add(workingDirectory);
            return _git.GetValueOrDefault(workingDirectory) ?? ProjectFacts.NotGit(workingDirectory, workingDirectory);
        }
    }

    private sealed class FakeLedger : IMemoryLedger
    {
        private readonly Dictionary<string, Dictionary<string, MemoryLedgerEntry>> _folders = [];

        public IReadOnlyDictionary<string, MemoryLedgerEntry> Get(Uri registry, string memoryFolder) =>
            _folders.GetValueOrDefault(memoryFolder) ?? [];

        private readonly Dictionary<string, MemoryCheckout> _checkouts = [];

        public MemoryCheckout? Checkout(Uri registry, string memoryFolder) => _checkouts.GetValueOrDefault(memoryFolder);

        public void Save(Uri registry, string memoryFolder, IReadOnlyDictionary<string, MemoryLedgerEntry> entries, MemoryCheckout? checkout = null, Guid? standIn = null)
        {
            _folders[memoryFolder] = new Dictionary<string, MemoryLedgerEntry>(entries);
            if (checkout is not null)
                _checkouts[memoryFolder] = checkout;
            if (standIn is { } id)
                _standIns[memoryFolder] = id;
        }

        private readonly Dictionary<string, Guid> _standIns = [];

        public Guid? StandIn(Uri registry, string memoryFolder) => _standIns.TryGetValue(memoryFolder, out var id) ? id : null;

        public void Place(Uri registry, string memoryFolder) => _standIns.Remove(memoryFolder);

        public IReadOnlyList<MemoryLedgerEntry> All(Uri registry) => [.. _folders.Values.SelectMany(f => f.Values)];

        public IDisposable? TryLock(Uri registry, string memoryFolder) => new MemoryStream();

        /// <summary>Drops every recorded checkout, as a ledger written before cli#218 holds none for a pushed folder.</summary>
        public void ForgetCheckouts() => _checkouts.Clear();
    }

    private sealed class FakeMachine : IMachineIdentity
    {
        public static readonly Guid Id = Guid.Parse("11111111-2222-3333-4444-555555555555");

        private bool _registered;

        public MachineInfo Get() => new(Id, "test", "linux");

        public bool IsRegisteredWith(Uri registry) => _registered;

        public void ForgetRegistration(Uri registry) => throw new NotSupportedException();

        public void Rename(string name) => throw new NotSupportedException();

        public void MarkRegistered(Uri registry) => _registered = true;
    }

    private sealed class FakeTokens(Func<SessionLookup> session) : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(session());
    }

    private sealed class CountingSearch(IEncodedDirectorySearch inner) : IEncodedDirectorySearch
    {
        public int Searches { get; private set; }

        public EncodedDirectoryMatches Find(string name, Func<string, string> encode)
        {
            Searches++;
            return inner.Find(name, encode);
        }
    }

    private sealed class FakeCatalog(params IHarness[] harnesses) : IHarnessCatalog
    {
        public IReadOnlyList<IHarness> All => harnesses;
        public string KnownIds => string.Join(", ", harnesses.Select(h => h.Id));
        public IHarness? ById(string id) => harnesses.FirstOrDefault(h => h.Id == id);
    }
}
