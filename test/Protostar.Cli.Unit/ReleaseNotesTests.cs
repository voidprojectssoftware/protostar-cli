using Protostar.Cli.Update;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

public class ReleaseNotesTests
{
    private static readonly ReleaseNotes Real = ReleaseNotes.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CHANGELOG.md")));

    private static ReleaseVersion V(string text) => ReleaseVersion.Parse(text)!;

    [Fact]
    public void Reads_every_release_of_the_real_file_newest_first()
    {
        Assert.Equal(
            ["0.10.0", "0.9.0", "0.8.1", "0.8.0", "0.7.0", "0.6.0", "0.5.0", "0.4.0", "0.3.0", "0.2.0", "0.1.0"],
            Real.Releases.Select(r => r.Version));
        Assert.Equal("2026-12-14", Real.Releases[0].Date);
    }

    [Fact]
    public void A_change_loses_its_links_hash_and_issue_tails_and_keeps_its_scope()
    {
        var change = Real.Releases[0].Changes[0];

        Assert.Equal(new ReleaseChange("Features", "cli", "memory delete, keeping the versions or erasing them with --all-versions"), change);
    }

    [Fact]
    public void A_link_inside_the_text_keeps_its_words()
    {
        var change = Assert.Single(Real.Releases.Single(r => r.Version == "0.9.0").Changes);

        Assert.Equal("memory", change.Scope);
        Assert.EndsWith("names every machine holding them (registry#101)", change.Text);
        Assert.DoesNotContain("http", change.Text);
    }

    [Fact]
    public void A_release_with_only_bug_fixes_has_only_that_group()
    {
        var release = Real.Releases.Single(r => r.Version == "0.8.1");

        Assert.Equal(["Bug Fixes"], release.Changes.Select(c => c.Group).Distinct());
        Assert.Equal(3, release.Changes.Count);
    }

    [Fact]
    public void Groups_are_kept_as_the_file_has_them()
    {
        Assert.Equal(["Features", "Bug Fixes", "Performance Improvements"], Real.Releases.Single(r => r.Version == "0.3.0").Changes.Select(c => c.Group).Distinct());
    }

    [Fact]
    public void A_change_without_a_scope_has_none()
    {
        var first = Real.Releases.Single(r => r.Version == "0.1.0").Changes[0];

        Assert.Null(first.Scope);
        Assert.Equal("add auth login/logout/status commands (PROT-7)", first.Text);
    }

    [Fact]
    public void A_heading_without_a_link_and_a_bullet_over_two_lines_are_read()
    {
        var notes = ReleaseNotes.Parse("# Changelog\r\n\r\n## 1.0.0 (2027-01-02)\r\n\r\n\r\n### ⚠ BREAKING CHANGES\r\n\r\n* **cli:** drop the old name\r\n  of a command\r\n\r\n### Features\r\n\r\n* one more\r\n");

        var release = Assert.Single(notes.Releases);
        Assert.Equal("2027-01-02", release.Date);
        Assert.Equal(
            [new ReleaseChange("BREAKING CHANGES", "cli", "drop the old name of a command"), new ReleaseChange("Features", null, "one more")],
            release.Changes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not markdown at all \0\u0001")]
    [InlineData("## \n### \n* \n## [](nothing) ()\n* **:** \n## [banana](x) (y)\n* a change under no version")]
    [InlineData("* a change before any release\n### Features")]
    public void A_malformed_or_empty_file_is_no_notes(string? markdown)
    {
        Assert.Empty(ReleaseNotes.Parse(markdown).Releases);
    }

    [Fact]
    public void A_version_seen_twice_keeps_the_first()
    {
        var notes = ReleaseNotes.Parse("## 1.0.0\n* new\n## 1.0.0\n* old\n");

        Assert.Equal("new", Assert.Single(notes.Releases).Changes.Single().Text);
    }

    [Theory]
    [InlineData("0.10.0", "0.10.0")]
    [InlineData("0.10.1-alpha.0.4", "0.10.0")]
    [InlineData("0.8.2", "0.8.1")]
    [InlineData("0.0.9", null)]
    public void This_versions_notes_are_the_newest_release_it_contains(string running, string? expected)
    {
        Assert.Equal(expected, Real.For(V(running))?.Version);
    }

    [Fact]
    public void Between_is_after_one_version_up_to_and_including_the_other()
    {
        Assert.Equal(["0.10.0", "0.9.0", "0.8.1", "0.8.0"], Real.Between(V("0.7.0"), V("0.10.0")).Select(r => r.Version));
        Assert.Equal(["0.10.0"], Real.Between(V("0.9.0"), V("0.10.1-alpha.0.4")).Select(r => r.Version));
        Assert.Empty(Real.Between(V("0.10.1-alpha.0.3"), V("0.10.1-alpha.0.4")));
        Assert.Empty(Real.Between(V("0.10.0"), V("0.9.0")));
    }

    [Fact]
    public void Changelog_json_reads_back()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            new ReleaseNotesJson("0.10.0", "0.8.1", Real.Between(V("0.8.1"), V("0.10.0")), ReleaseNotes.ChangelogUrl), ReleaseNotes.JsonOptions);

        var back = ReleaseNotes.FromJson(json)!;

        Assert.Equal(["0.10.0", "0.9.0"], back.Select(r => r.Version));
        Assert.Equal(Real.Releases[0].Changes, back[0].Changes);
        Assert.DoesNotContain("\"scope\":null", json);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Updated.")]
    [InlineData("{\"releases\":[{\"version\":\"banana\",\"changes\":[]}]}")]
    public void Output_that_is_not_changelog_json_is_no_notes(string output)
    {
        Assert.True(ReleaseNotes.FromJson(output) is null or { Count: 0 });
    }

    private const string EdgeCommits = """
        feat(cli): history is one row per version (#215) (#332)
        test(cli): flaky Windows unit tests wait on signals (#282) (#313)
        fix(cli): a hook on a busy machine keeps its span (#318)
        feat(sessions)!: uploads go as zstd (registry#221) (#335)
        perf: a hook's probe warms the connection
        not a conventional commit
        chore: release 0.13.0
        """;

    [Fact]
    public void An_edge_builds_commits_read_as_a_release_would_list_them()
    {
        Assert.Equal(
            [
                new ReleaseChange("Features", "cli", "history is one row per version"),
                new ReleaseChange("Features", "sessions", "uploads go as zstd (registry#221)"),
                new ReleaseChange("Bug Fixes", "cli", "a hook on a busy machine keeps its span"),
                new ReleaseChange("Performance Improvements", null, "a hook's probe warms the connection"),
            ],
            ReleaseNotes.ParseCommits(EdgeCommits));
        Assert.Empty(ReleaseNotes.ParseCommits(null));
    }

    [Fact]
    public void Changelog_on_an_edge_build_shows_its_own_changes_then_the_newest_release()
    {
        var notes = new ReleaseNotes(Real.Releases, ReleaseNotes.ParseCommits(EdgeCommits));

        var output = Render(() => ReleaseNotesPresenter.Render(notes, V("0.10.1-alpha.0.4"), since: null, json: false));

        Assert.Matches(
            "(?s)This is 0.10.1-alpha.0.4, an edge build. What it has that no release has yet, then 0.10.0's notes:\n0.10.1-alpha.0.4\n  Features\n    cli: history is one row per version.*0.10.0 \\(2026-12-14\\)",
            output);
        Assert.DoesNotContain("flaky", output);
    }

    [Fact]
    public void Changelog_on_an_edge_build_without_its_changes_says_whose_notes_these_are()
    {
        var output = Render(() => ReleaseNotesPresenter.Render(Real, V("0.10.1-alpha.0.4"), since: null, json: false));

        Assert.StartsWith("This is 0.10.1-alpha.0.4, an edge build after 0.10.0. These are 0.10.0's notes; what changed since is not in them:\n0.10.0 (2026-12-14)", output);
    }

    [Fact]
    public void Changelog_json_on_an_edge_build_has_its_changes_and_a_release_or_since_has_none()
    {
        var notes = new ReleaseNotes(Real.Releases, ReleaseNotes.ParseCommits(EdgeCommits));
        var edge = ReleaseNotesPresenter.Unreleased(notes, V("0.10.1-alpha.0.4"), since: null);

        var json = System.Text.Json.JsonSerializer.Serialize(
            new ReleaseNotesJson("0.10.1-alpha.0.4", null, [notes.For(V("0.10.1-alpha.0.4"))!], ReleaseNotes.ChangelogUrl, edge), ReleaseNotes.JsonOptions);

        Assert.Equal(4, System.Text.Json.Nodes.JsonNode.Parse(json)!["unreleased"]!.AsArray().Count);
        Assert.Equal(["0.10.0"], ReleaseNotes.FromJson(json)!.Select(r => r.Version));
        Assert.Null(ReleaseNotesPresenter.Unreleased(notes, V("0.10.0"), since: null));
        Assert.Null(ReleaseNotesPresenter.Unreleased(notes, V("0.10.1-alpha.0.4"), since: V("0.9.0")));
        Assert.Null(ReleaseNotesPresenter.Unreleased(Real, V("0.10.1-alpha.0.4"), since: null));
    }

    private static string Render(Func<int> render)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output) });
        using (FlowConsole.Capture(console))
            render();
        // With CI set, Spectre still writes bold as an escape code whatever the console's settings say; only the words are asserted.
        return System.Text.RegularExpressions.Regex.Replace(output.ToString(), "\u001b\\[[0-9;]*m", "").Replace("\r", "");
    }

    [Fact]
    public void Many_releases_are_cut_with_the_command_for_the_rest()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output) });

        var cut = ReleaseNotesPresenter.WriteNews(console, V("0.4.0"), Real.Between(V("0.4.0"), V("0.10.0")));

        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd()).ToList();
        var total = Real.Between(V("0.4.0"), V("0.10.0")).Sum(r => r.Changes.Count);
        Assert.True(cut);
        Assert.Equal(ReleaseNotesPresenter.Cap, lines.Count(l => l.StartsWith("    ", StringComparison.Ordinal)));
        Assert.Equal($"  {total - ReleaseNotesPresenter.Cap} more. To see them all: protostar changelog --since 0.4.0", lines[^1]);
    }

    [Fact]
    public void Notes_that_fit_are_not_cut()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output) });

        Assert.False(ReleaseNotesPresenter.WriteNews(console, V("0.8.1"), Real.Between(V("0.8.1"), V("0.10.0"))));
        Assert.DoesNotContain("more.", output.ToString());
    }
}
