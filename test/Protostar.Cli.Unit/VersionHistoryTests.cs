using System.Text;
using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;
using Protostar.Cli.Versions;
using Xunit;
using static Protostar.Cli.Unit.SkillPushServiceTests;

namespace Protostar.Cli.Unit;

/// <summary>
/// Contract tests for <see cref="LineDiff"/>, the comparisons <see cref="VersionHistoryService"/> makes of two versions, how it finds
/// a skill's history (an old registry, a deleted skill), and the filtered closing line of <c>skills list NAME</c> (cli#258).
/// </summary>
public sealed class VersionHistoryTests
{
    private const string Registry = "https://registry.test";

    // ----- LineDiff -----

    [Fact]
    public void The_same_text_has_no_diff_whatever_its_line_endings()
    {
        Assert.Empty(LineDiff.Unified("a\nb\n", "a\r\nb\r\n")!);
    }

    [Fact]
    public void A_changed_line_comes_with_three_lines_of_context_each_side()
    {
        var before = string.Join('\n', Enumerable.Range(1, 10).Select(i => $"line {i}")) + "\n";
        var after = before.Replace("line 5\n", "line five\n");

        Assert.Equal(
            ["@@ -2,7 +2,7 @@", " line 2", " line 3", " line 4", "-line 5", "+line five", " line 6", " line 7", " line 8"],
            LineDiff.Unified(before, after));
    }

    [Fact]
    public void Changes_far_apart_are_separate_hunks()
    {
        var lines = Enumerable.Range(1, 20).Select(i => $"{i}").ToArray();
        var before = string.Join('\n', lines) + "\n";
        lines[1] = "two";
        lines[18] = "nineteen";
        var after = string.Join('\n', lines) + "\n";

        var hunks = LineDiff.Unified(before, after)!.Where(l => l.StartsWith("@@", StringComparison.Ordinal)).ToList();

        Assert.Equal(["@@ -1,5 +1,5 @@", "@@ -16,5 +16,5 @@"], hunks);
    }

    [Fact]
    public void A_file_that_appears_is_all_added_lines()
    {
        Assert.Equal(["@@ -0,0 +1,2 @@", "+a", "+b"], LineDiff.Unified("", "a\nb\n"));
    }

    [Fact]
    public void Texts_too_long_to_compare_have_no_diff()
    {
        var big = string.Concat(Enumerable.Range(0, 2_001).Select(i => $"{i}\n"));

        Assert.Null(LineDiff.Unified(big, big + "more\n"));
    }

    // ----- CompareSkill and CompareAgent -----

    private static RegistrySkillFile File(string path, string text) => new(path, SkillFileReader.Hash([new SkillUploadFile(path, Encoding.UTF8.GetBytes(text))]), Encoding.UTF8.GetBytes(text));

    [Fact]
    public void A_skill_diff_shows_SKILL_md_first_with_its_lines_then_names_the_other_files_that_changed()
    {
        var diffs = VersionHistoryService.CompareSkill(
            [File("SKILL.md", "a\n"), File("same.md", "x"), File("gone.md", "x"), File("edited.md", "1")],
            [File("SKILL.md", "b\n"), File("same.md", "x"), File("new.md", "x"), File("edited.md", "2")]);

        Assert.Equal(
            [("SKILL.md", "changed", true), ("edited.md", "changed", false), ("gone.md", "removed", false), ("new.md", "added", false)],
            diffs.Select(d => (d.Path, d.Change, d.Lines is not null)));
        Assert.Equal(["@@ -1 +1 @@", "-a", "+b"], diffs[0].Lines);
    }

    [Fact]
    public void Two_versions_of_an_agent_with_the_same_file_have_no_diff_and_a_moved_file_says_where_it_was()
    {
        var older = new RemoteAgentContent { Path = "reviewer.md", ContentHash = "H1", Content = Encoding.UTF8.GetBytes("a\n") };

        Assert.Empty(VersionHistoryService.CompareAgent(older, older));
        var moved = Assert.Single(VersionHistoryService.CompareAgent(older, older with { Path = "code-reviewer.md" }));
        Assert.Equal(("code-reviewer.md", "reviewer.md"), (moved.Path, moved.OldPath));
    }

    // ----- HistoryAsync -----

    private static RegistryMeta Meta(params string[] capabilities) => new() { ApiMajors = [1], Capabilities = ["skills", .. capabilities] };

    private static VersionHistoryService Service(FakeRegistryApi api, FakeVersions versions, LocalSkill? local = null) =>
        new(new SkillChangeService(new Tokens(), api, new RegistryCapabilities(api), new FakeLedger(), new FakeFacts(), null!, new FakeMachine(), new FakeMachineRegistration(), ModelSyncState.Of(api)),
            null!, new RegistryCapabilities(api), new Tokens(), api, null!, null!, versions, local ?? new LocalSkill(null), null!);

    [Fact]
    public async Task A_registry_without_version_lists_is_named_too_old_before_anything_is_looked_up()
    {
        var api = new FakeRegistryApi { Meta = Meta() };
        var versions = new FakeVersions();

        var result = await Service(api, versions).HistoryAsync(new HistoryRequest(HistoryKind.Skill, "notes", Registry, null), CancellationToken.None);

        Assert.True(result.Find.TooOld);
        Assert.Empty(versions.Asked);
    }

    [Fact]
    public async Task A_deleted_global_skill_still_has_its_history_listed()
    {
        var api = new FakeRegistryApi { Meta = Meta(RegistryCapability.SkillVersions) };
        api.Removed.Add(new RegistryRemovedSkill("notes", null, 2, null));
        api.Removed.Add(new RegistryRemovedSkill("renamed-away", null, 2, "elsewhere"));
        var versions = new FakeVersions();

        var deleted = await Service(api, versions).HistoryAsync(new HistoryRequest(HistoryKind.Skill, "notes", Registry, null), CancellationToken.None);
        var renamed = await Service(api, versions).HistoryAsync(new HistoryRequest(HistoryKind.Skill, "renamed-away", Registry, null), CancellationToken.None);

        Assert.Equal(("notes", (Guid?)null), (deleted.Find.Target!.Name, deleted.Find.Target.ProjectId));
        Assert.NotNull(deleted.History);
        Assert.Null(renamed.Find.Target);
        Assert.Equal(SkillPullRunFailure.SkillNotFound, renamed.Find.SkillFind!.Failure);
        Assert.Equal(["notes"], versions.Asked);
    }

    // ----- DiffLocalAsync -----

    [Fact]
    public async Task Diff_local_compares_this_machines_copy_with_the_current_version_and_sends_nothing()
    {
        var api = new FakeRegistryApi { Meta = Meta(RegistryCapability.SkillRedactedRead) };
        api.Skills.Add(new RegistrySkill("notes", null, 3, "H", DateTimeOffset.UtcNow));
        api.Contents["notes"] = new RegistrySkillContent("notes", 3, "H", [File("SKILL.md", "a\n")]);
        var local = new LocalSkill(new SkillLocalShow(
            new DiscoveredSkill { Name = "notes", Scope = SkillScope.Global, Path = "/home/a/.claude/skills/notes" },
            [new SkillUploadFile("SKILL.md", Encoding.UTF8.GetBytes("a\nb\n")), new SkillUploadFile("extra.md", [1])], null));

        var result = await Service(api, new FakeVersions(), local).DiffLocalAsync(new HistoryRequest(HistoryKind.Skill, "notes", Registry, null), "/harness", CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal((3, "/home/a/.claude/skills/notes"), (result.From, result.LocalPath));
        Assert.Equal([("SKILL.md", "changed"), ("extra.md", "added")], result.Files.Select(f => (f.Path, f.Change)));
        Assert.Equal(["@@ -1 +1,2 @@", " a", "+b"], result.Files[0].Lines);
        Assert.Equal(("notes", "/harness"), local.Asked);
        Assert.Empty(api.Pushed);
    }

    [Fact]
    public async Task Diff_local_without_a_copy_here_says_why()
    {
        var api = new FakeRegistryApi { Meta = Meta(RegistryCapability.SkillRedactedRead) };
        api.Skills.Add(new RegistrySkill("notes", null, 1, "H", DateTimeOffset.UtcNow));

        var result = await Service(api, new FakeVersions(), new LocalSkill(new SkillLocalShow(null, null, "There is no skill named 'notes' on this machine.")))
            .DiffLocalAsync(new HistoryRequest(HistoryKind.Skill, "notes", Registry, null), null, CancellationToken.None);

        Assert.Equal("There is no skill named 'notes' on this machine.", result.Error);
        Assert.Empty(api.Downloaded);
    }

    private sealed class LocalSkill(SkillLocalShow? copy) : ISkillEditService
    {
        public (string Name, string? HarnessHome)? Asked { get; private set; }

        public SkillLocalShow ShowLocal(string name, string? harnessHome, string? projectStart)
        {
            Asked = (name, harnessHome);
            return copy!;
        }

        public Task<SkillShowResult> ShowAsync(SkillTargetRequest request, int? version, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SkillEditStart> StartEditAsync(SkillTargetRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SkillEditResult> FinishEditAsync(SkillDraft draft, string? harnessHome, string? projectStart, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SkillCreateCheck> CheckCreateAsync(SkillCreateRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SkillCreateResult> CreateAsync(SkillCreateCheck check, byte[] manifest, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    // ----- the closing line of a filtered list -----

    [Fact]
    public void A_list_filtered_to_names_speaks_for_those_names_never_the_whole_registry()
    {
        Assert.Contains("Everything in", SkillPullPresenter.AllHere([], "https://r", allMatch: true));
        Assert.Equal("[bold]money-math[/] is on this machine and matches the registry.", SkillPullPresenter.AllHere(["money-math"], "https://r", allMatch: true));
        Assert.Equal("Nothing to pull for [bold]money-math[/].", SkillPullPresenter.AllHere(["money-math"], "https://r", allMatch: false));
        Assert.DoesNotContain("Everything", SkillPullPresenter.AllHere(["a", "b", "c", "d"], "https://r", allMatch: true));
    }

    private sealed class Tokens : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) =>
            Task.FromResult(SessionLookups.Of(new StoredToken { Registry = Registry, AccessToken = "token", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) }));
    }

    private sealed class FakeVersions : IVersionHistoryApi
    {
        public List<string> Asked { get; } = [];

        public Task<ApiResult<RegistryHistory>> GetVersionsAsync(
            Uri registry, string accessToken, HistoryKind kind, string name, Guid? projectId, CancellationToken cancellationToken)
        {
            Asked.Add(name);
            return Task.FromResult(ApiResult<RegistryHistory>.Success(new RegistryHistory(name, projectId, true, [])));
        }
    }
}
