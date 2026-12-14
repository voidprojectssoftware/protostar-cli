using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Commands;
using Protostar.Cli.Update;
using Spectre.Console.Cli;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The first-run rule of ADR 0005: when the notes are shown, and when the record of the last version moves.</summary>
public sealed class WhatsNewNoticeTests : IDisposable
{
    private static readonly ReleaseNotes Notes = ReleaseNotes.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CHANGELOG.md")));

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "protostar-whatsnew-" + Guid.NewGuid().ToString("N"));
    private readonly List<(string? From, string To, string[] Releases)> _shown = [];

    private string RecordFile => Path.Combine(_dir, "version-seen.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private WhatsNewNotice Notice(string version, bool watched = true) =>
        new(ReleaseVersion.Parse(version), Notes, () => watched, (from, to, news) => _shown.Add((from?.Text, to.Text, [.. news.Select(r => r.Version)])), () => _dir);

    private void Record(string version)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(RecordFile, JsonSerializer.Serialize(new { version }));
    }

    private string? Recorded() =>
        File.Exists(RecordFile) ? JsonDocument.Parse(File.ReadAllText(RecordFile)).RootElement.GetProperty("version").GetString() : null;

    private static void Run(WhatsNewNotice notice, string command = "status", CommandSettings? settings = null)
    {
        var context = new CommandContext([], new NoArguments(), command, null);
        settings ??= new SearchCommand.Settings();
        var result = 0;
        notice.Intercept(context, settings);
        notice.InterceptResult(context, settings, ref result);
    }

    // What a version from before the record (0.6.0 to 0.10.0) leaves behind: the update notice's file, and no record.
    private void RanBefore()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "update-check.json"), """{"checkedAt":"2026-12-13T00:00:00+00:00","channel":"latest","newest":"0.10.0"}""");
    }

    [Fact]
    public void A_fresh_install_records_its_version_and_says_nothing()
    {
        Run(Notice("0.10.0"));

        Assert.Empty(_shown);
        Assert.Equal("0.10.0", Recorded());
    }

    [Fact]
    public void A_fresh_install_signed_in_by_a_script_is_still_a_fresh_install()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "credentials.json"), "{}");
        File.WriteAllText(Path.Combine(_dir, "config.json"), "{}");

        Run(Notice("0.10.0"));

        Assert.Empty(_shown);
        Assert.Equal("0.10.0", Recorded());
    }

    [Fact]
    public void An_upgrade_from_a_version_that_kept_no_record_shows_this_release_once()
    {
        RanBefore();

        Run(Notice("0.10.0"));
        Run(Notice("0.10.0"));

        var shown = Assert.Single(_shown);
        Assert.Equal((null, "0.10.0"), (shown.From, shown.To));
        Assert.Equal(["0.10.0"], shown.Releases);
        Assert.Equal("0.10.0", Recorded());
    }

    [Fact]
    public void An_edge_build_with_no_record_shows_the_newest_release_it_contains()
    {
        RanBefore();

        Run(Notice("0.10.1-alpha.0.4"));

        var shown = Assert.Single(_shown);
        Assert.Null(shown.From);
        Assert.Equal(["0.10.0"], shown.Releases);
        Assert.Equal("0.10.1-alpha.0.4", Recorded());
    }

    [Fact]
    public void Nobody_watching_an_upgrade_with_no_record_neither_sees_the_notes_nor_uses_them_up()
    {
        RanBefore();

        Run(Notice("0.10.0", watched: false));

        Assert.Empty(_shown);
        Assert.Null(Recorded());

        Run(Notice("0.10.0"));

        Assert.Equal(["0.10.0"], Assert.Single(_shown).Releases);
    }

    [Fact]
    public void The_changelog_command_with_no_record_records_without_repeating_itself()
    {
        RanBefore();

        Run(Notice("0.10.0"), "changelog", new ChangelogCommand.Settings());

        Assert.Empty(_shown);
        Assert.Equal("0.10.0", Recorded());
    }

    [Fact]
    public void After_an_upgrade_the_releases_crossed_are_shown_once()
    {
        Record("0.7.0");

        Run(Notice("0.10.0"));
        Run(Notice("0.10.0"));

        var shown = Assert.Single(_shown);
        Assert.Equal(("0.7.0", "0.10.0"), (shown.From, shown.To));
        Assert.Equal(["0.10.0", "0.9.0", "0.8.1", "0.8.0"], shown.Releases);
        Assert.Equal("0.10.0", Recorded());
    }

    [Fact]
    public void The_same_version_says_nothing_and_writes_nothing()
    {
        Record("0.10.0");
        var before = File.GetLastWriteTimeUtc(RecordFile);
        File.SetLastWriteTimeUtc(RecordFile, before.AddDays(-1));

        Run(Notice("0.10.0"));

        Assert.Empty(_shown);
        Assert.Equal(before.AddDays(-1), File.GetLastWriteTimeUtc(RecordFile));
    }

    [Fact]
    public void A_downgrade_says_nothing_and_records_the_version_that_ran()
    {
        Record("0.10.0");

        Run(Notice("0.9.0"));

        Assert.Empty(_shown);
        Assert.Equal("0.9.0", Recorded());
    }

    [Fact]
    public void Edge_to_edge_with_no_release_between_says_nothing()
    {
        Record("0.10.1-alpha.0.3");

        Run(Notice("0.10.1-alpha.0.4"));

        Assert.Empty(_shown);
        Assert.Equal("0.10.1-alpha.0.4", Recorded());
    }

    [Fact]
    public void Edge_after_a_release_shows_the_releases_it_contains()
    {
        Record("0.9.0");

        Run(Notice("0.10.1-alpha.0.4"));

        Assert.Equal(["0.10.0"], Assert.Single(_shown).Releases);
    }

    public static TheoryData<string, CommandSettings> ForAProgram => new()
    {
        { "search", new SearchCommand.Settings { Json = true } },
        { "push", new AgentsPushCommand.Settings { FromHook = true } },
        { "push", new SessionsPushCommand.Settings { Session = "x.jsonl" } },
        { "mcp", new SearchCommand.Settings() },
    };

    [Theory]
    [MemberData(nameof(ForAProgram))]
    public void A_program_neither_sees_the_notes_nor_uses_them_up(string command, CommandSettings settings)
    {
        Record("0.7.0");

        Run(Notice("0.10.0"), command, settings);

        Assert.Empty(_shown);
        Assert.Equal("0.7.0", Recorded());
    }

    [Fact]
    public void Nobody_watching_neither_sees_the_notes_nor_uses_them_up()
    {
        Record("0.7.0");
        var notice = Notice("0.10.0", watched: false);

        Run(notice);
        notice.Seen(ReleaseVersion.Parse("0.10.0")!);

        Assert.Empty(_shown);
        Assert.Equal("0.7.0", Recorded());
    }

    [Fact]
    public void The_changelog_command_records_without_repeating_itself()
    {
        Record("0.7.0");

        Run(Notice("0.10.0"), "changelog", new ChangelogCommand.Settings());

        Assert.Empty(_shown);
        Assert.Equal("0.10.0", Recorded());
    }

    [Fact]
    public void An_update_that_printed_the_notes_records_the_new_version()
    {
        Record("0.9.0");
        var notice = Notice("0.9.0");

        Run(notice, "update", new UpdateCommand.Settings());
        notice.Seen(ReleaseVersion.Parse("0.10.0")!);

        Assert.Empty(_shown);
        Assert.Equal("0.10.0", Recorded());
    }

    [Fact]
    public void An_unreadable_record_counts_as_a_fresh_install()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(RecordFile, "{not json");

        Run(Notice("0.10.0"));

        Assert.Empty(_shown);
        Assert.Equal("0.10.0", Recorded());
    }

    [Fact]
    public void No_folder_for_protostars_files_is_no_notice()
    {
        var notice = new WhatsNewNotice(ReleaseVersion.Parse("0.10.0"), Notes, () => true, (_, _, _) => _shown.Add(default),
            () => throw new NoConfigDirException("none"));

        Run(notice);

        Assert.Empty(_shown);
    }

    private sealed class NoArguments : IRemainingArguments
    {
        public ILookup<string, string?> Parsed { get; } = Array.Empty<string>().ToLookup(a => a, a => (string?)a);
        public IReadOnlyList<string> Raw { get; } = [];
    }
}
