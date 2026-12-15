using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Machines;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Council wave 3 (cli#327): lists and sign-in lines say whose items are, ids stay out of the way, and wrapped lines keep their indent.</summary>
public sealed class WhoseItIsTests
{
    private static readonly Uri Registry = new("https://registry.test");
    private static readonly ClaudeCodeHarness Harness = new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());
    private static readonly HarnessCatalog Catalog = new([Harness]);
    private static readonly Guid SkillId = Guid.Parse("0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e11");
    private static readonly Guid Unnamed = Guid.Parse("d6921baa-1111-2222-3333-444455556666");

    private static RegistryProvenance From(Guid machine, string? name) => new(machine, name, "linux", "ubuntu 22.04", null, null, null, null, null);

    private static SkillRemoteResult Skills() => new(SkillPullRunFailure.None, null, Registry,
    [
        new SkillComparison(Harness, "sofia-sql-style", SkillSyncState.NotInstalled,
            new RegistrySkill("sofia-sql-style", "How Sofia writes SQL: CTEs first, then the joins, with a long description", 1, "h", DateTimeOffset.UtcNow,
                Id: SkillId, Provenance: From(Guid.NewGuid(), "sofia-laptop")), null, null),
        new SkillComparison(Harness, "acme-deploy-preview", SkillSyncState.OtherProject,
            new RegistrySkill("acme-deploy-preview", "Deploy a preview of acme-web", 2, "h", DateTimeOffset.UtcNow, Guid.NewGuid(), "acme-web",
                Id: Guid.NewGuid(), Provenance: From(Unnamed, null)), null, null, "other project", "acme-web"),
    ]);

    [Fact]
    public void Skills_list_names_the_machine_each_came_from_and_leaves_ids_out()
    {
        var output = Render(160, () => SkillPullPresenter.RenderList(Skills(), Catalog, json: false));

        Assert.Contains("From", output);
        Assert.Contains("sofia-laptop", output);
        Assert.DoesNotContain(SkillId.ToString(), output);
    }

    [Fact]
    public void Ids_shows_each_skill_s_id_under_its_name()
    {
        var output = Render(160, () => SkillPullPresenter.RenderList(Skills(), Catalog, json: false, ids: true));

        Assert.Contains(SkillId.ToString(), output);
    }

    [Fact]
    public void An_unregistered_machine_is_explained_once_under_the_table()
    {
        var output = Render(160, () => SkillPullPresenter.RenderList(Skills(), Catalog, json: false));

        Assert.Contains("unregistered machine d6921baa", output);
        Assert.Single(output.Split('\n'), l => l.Contains(MachineLabels.UnregisteredNote, StringComparison.Ordinal));
    }

    [Fact]
    public void A_narrow_terminal_keeps_Scope_and_drops_the_description_and_the_machine_first()
    {
        var output = Render(60, () => SkillPullPresenter.RenderList(Skills(), Catalog, json: false));

        Assert.Contains("Scope", output);
        Assert.Contains("(acme-web)", output);
        Assert.DoesNotContain("Description", output);
        Assert.DoesNotContain("From", output);
        Assert.DoesNotContain(MachineLabels.UnregisteredNote, output);
    }

    // cli#352: a count alone, "Everything on this account is yours: 1 machine", read as this one while setup talked about
    // old-laptop (council wave 6), so the line names the machines.
    [Theory]
    [InlineData(null, false, 0, "")]
    [InlineData("", false, 0, " No machine backs up here yet.")]
    [InlineData("", false, 1, " No machine backs up here yet; 1 connected app (`protostar machines` explains it).")]
    [InlineData("old-laptop", false, 0, " old-laptop already backs up here.")]
    [InlineData("old-laptop", false, 1, " old-laptop already backs up here; 1 connected app (`protostar machines` explains it).")]
    [InlineData("", true, 0, " This machine already backs up here.")]
    [InlineData("old-laptop", true, 2, " This machine and old-laptop already back up here; 2 connected apps (`protostar machines` explains them).")]
    [InlineData("old-laptop,desk", false, 0, " old-laptop and desk already back up here.")]
    [InlineData("a,b,c", false, 0, " a, b and c already back up here.")]
    [InlineData("a,b,c,d,e", false, 0, " a, b and 3 more machines already back up here.")]
    public void The_sign_in_names_the_machines_that_back_up_to_the_account(string? others, bool thisMachine, int apps, string expected)
    {
        var count = others is null ? null : new AccountMachineCount(0, apps)
        {
            Others = others.Split(',', StringSplitOptions.RemoveEmptyEntries),
            RecordedAs = thisMachine ? "here" : null,
            NamedHere = "here",
        };

        Assert.Equal(expected, SignInPresenter.Account(count));
    }

    // cli#352: one access token's machine is named after the host by `auth login --token` and after the token in PROTOSTAR_TOKEN,
    // so the one record in the registry changed name between the two (the wave 6 proof's vm-dev-01 and council-1).
    [Theory]
    [InlineData(true, " This machine already backs up here. This machine is 'vm-dev-01' in the registry, and backs up from here as 'council-1', the name of the access token in PROTOSTAR_TOKEN. Pass the same `--machine-name NAME` both ways to keep one name.")]
    [InlineData(false, " This machine already backs up here. This machine is 'council-1' in the registry, and backs up from here as 'vm-dev-01'. Pass the same `--machine-name NAME` both ways to keep one name.")]
    public void The_sign_in_says_when_this_machine_is_in_the_registry_under_another_name(bool environment, string expected)
    {
        var (recorded, here) = environment ? ("vm-dev-01", "council-1") : ("council-1", "vm-dev-01");

        Assert.Equal(expected, SignInPresenter.Account(new AccountMachineCount(1) { RecordedAs = recorded, NamedHere = here, NamedByEnvironmentToken = environment }));
    }

    [Fact]
    public void Auth_status_names_the_accounts_machines()
    {
        var check = new SessionCheck(Registry, null, SessionVerification.Verified, "priya");

        var output = Render(200, () => SignInPresenter.RenderStatus(check, RegistrySource.Flag, machines: new AccountMachineCount(2) { Others = ["old-laptop"], RecordedAs = "here", NamedHere = "here" }));

        Assert.Contains("Signed in to https://registry.test as priya. This machine and old-laptop already back up here.", output);
    }

    [Theory]
    [InlineData(null, true, "Once it is deleted, you are asked whether this machine's copies go too. A copy with changes never pushed is kept.")]
    [InlineData(null, false, "This machine's copies are kept: only the registry's copy goes.")]
    [InlineData(false, true, "This machine's copies are kept: only the registry's copy goes.")]
    [InlineData(true, true, "This machine's copies go too, apart from any with changes never pushed.")]
    public void The_delete_prompt_says_what_the_help_says_about_local_copies(bool? local, bool asked, string expected) =>
        Assert.Equal(expected, SkillChangePresenter.LocalFiles(local, asked, "copy"));

    [Fact]
    public void Sessions_list_at_80_columns_keeps_the_machine_and_cuts_the_title_instead()
    {
        // Council wave 4: at 80 columns the Machine column went, and the titles kept 15 characters.
        var machine = Guid.NewGuid();
        RemoteTranscript Session(string key, string title, string project, int subagents = 0) => new()
        {
            Harness = "claude-code", Key = key, Kind = "session", Title = title, Project = project, MachineId = machine,
            MachineName = "old-laptop", LastActivityAt = new DateTimeOffset(2026, 10, 14, 9, 7, 0, TimeSpan.Zero), UserMessages = 4,
            Length = 37 * 1024, SubagentCount = subagents,
        };
        var result = new SessionListResult(SessionSyncFailure.None, null, Registry,
        [
            new ListedSession(Session("27df036a-3b9c-5958-8167-5e909c388a39", "Fix checkout total off by one cent", "acme-web"), null),
            new ListedSession(Session("3b0db033-7012-5310-85de-89199b7a64d6", "Add coupon stacking rules", "data-pipeline", subagents: 1), null),
        ]);

        var output = Render(80, () => SessionsPresenter.RenderList(result, Catalog, new TranscriptListQuery(null, null, null, null, 20), json: false));

        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.All(lines, l => Assert.True(l.TrimEnd().Length <= 80, l));
        Assert.Contains("Machine", lines[1]);
        Assert.Contains("old-laptop", output);
        Assert.Contains("Fix check", output);
        Assert.Contains("27df036a", output);
        Assert.Contains("3b0db033 +1", output);

        // Council wave 6: "+1" is explained under the table, and a Backup column that says "backed up" on every row is left out.
        Assert.Contains(SessionsPresenter.SubagentsNote, output);
        Assert.DoesNotContain("Backup", output);
    }

    [Fact]
    public void Sessions_list_shows_the_backup_column_when_a_session_is_not_backed_up()
    {
        RemoteTranscript Session(string key) => new()
        {
            Harness = "claude-code", Key = key, Kind = "session", Title = "Fix checkout", Project = "acme-web", MachineId = Guid.NewGuid(),
            MachineName = "old-laptop", LastActivityAt = new DateTimeOffset(2026, 10, 14, 9, 7, 0, TimeSpan.Zero), UserMessages = 4, Length = 1024,
        };
        var result = new SessionListResult(SessionSyncFailure.None, null, Registry,
        [
            new ListedSession(Session("27df036a-3b9c-5958-8167-5e909c388a39"), null),
            new ListedSession(Session("3b0db033-7012-5310-85de-89199b7a64d6"), new PendingBackup(2048, InRegistry: false, FromFile: false, "/x.jsonl", DateTimeOffset.UtcNow)),
        ]);

        var output = Render(160, () => SessionsPresenter.RenderList(result, Catalog, new TranscriptListQuery(null, null, null, null, 20), json: false));

        Assert.Contains("Backup", output);
        Assert.Contains("backed up", output);
        Assert.Contains("not backed up", output);
        Assert.DoesNotContain(SessionsPresenter.SubagentsNote, output);
    }

    [Fact]
    public void Memories_list_dates_a_file_by_when_it_was_written_and_hides_ids()
    {
        var id = Guid.NewGuid();
        var written = new DateTimeOffset(2026, 10, 28, 9, 30, 0, TimeSpan.Zero);
        var file = new MemoryListedFile("polars_migration_parked.md", 1, DateTimeOffset.UtcNow, [new MemoryCopy(Guid.NewGuid(), "old-laptop", "/x", 1, null, false, null)])
        {
            Id = id,
            WrittenAt = written,
        };
        var result = new MemoryListResult(SessionSyncFailure.None, null, Registry, [new MemoryListedProject(Guid.NewGuid(), "data-pipeline", [file])], [], null);
        var request = new MemoryListRequest(null, null, null, false, "/");

        var output = Render(160, () => MemoryBrowsePresenter.RenderList(result, request, Catalog, json: false));
        var withIds = Render(160, () => MemoryBrowsePresenter.RenderList(result, request, Catalog, json: false, ids: true));

        Assert.Contains("Written", output);
        Assert.Contains(written.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), output);
        Assert.DoesNotContain(id.ToString(), output);
        Assert.Contains(id.ToString()[..8], withIds);
        Assert.DoesNotContain(id.ToString(), withIds);
    }

    [Fact]
    public void A_wrapped_line_keeps_its_indent_and_the_subagent_bar()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 40;
        var writer = new ConversationWriter(console, output, plain: false);

        writer.Indented([new Span("│"), new Span(" "), new Span("      ")], [new Span("one two three four five six seven eight nine ten eleven twelve")]);
        writer.Flush();

        var lines = output.ToString().Replace("\r", "").TrimEnd('\n').Split('\n');
        Assert.True(lines.Length > 1);
        Assert.All(lines, l => Assert.StartsWith("│       ", l, StringComparison.Ordinal));
        Assert.All(lines, l => Assert.True(l.Length <= 40, l));
        Assert.Equal("one two three four five six seven eight nine ten eleven twelve", string.Join(" ", lines.Select(l => l[8..].Trim())));
    }

    [Theory]
    [InlineData("/home/old/repos/acme-web/src/cart/total.ts", "src/cart/total.ts")]
    [InlineData("/home/old/repos/acme-web", "/home/old/repos/acme-web")]
    [InlineData("/home/old/repos/acme-website/x.ts", "/home/old/repos/acme-website/x.ts")]
    [InlineData("/etc/hosts", "/etc/hosts")]
    public void A_path_under_the_other_machine_s_checkout_is_shown_relative_to_the_project(string path, string expected) =>
        Assert.Equal(expected, new SessionPaths("/home/old/repos/acme-web", "acme-web", null).Relative(path));

    [Fact]
    public void The_new_item_question_names_the_item_and_the_machine_it_came_from()
    {
        var output = new StringWriter();
        var inner = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.Yes,
        });
        inner.Profile.Width = 160;
        bool answer;
        using (FlowConsole.Capture(inner))
            answer = Sync.SyncPresenter.AskNew([new Sync.NewItem(ClusterItemKind.Skill, "sofia-sql-style", null, null, "sofia-laptop")]);

        // The test runner is no terminal, so the question takes its default, install, and says so on one line (cli#337).
        Assert.True(answer);
        var text = output.ToString();
        Assert.Contains("Another machine added 1 item since this machine last synced.", text);
        Assert.Matches(@"\r?\n    skill sofia-sql-style +from sofia-laptop\r?\n", text);
        Assert.Contains("Install it here? Yes: the default, as there is no terminal to ask on.", text);
    }

    [Fact]
    public void Several_new_items_are_listed_each_with_its_machine_and_an_unregistered_one_is_explained()
    {
        var output = new StringWriter();
        var inner = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.Yes,
        });
        inner.Profile.Width = 200;
        using (FlowConsole.Capture(inner))
        {
            Sync.SyncPresenter.AskNew(
            [
                new Sync.NewItem(ClusterItemKind.Skill, "sofia-sql-style", null, null, "sofia-laptop"),
                new Sync.NewItem(ClusterItemKind.Agent, "money-math", null, null, MachineLabels.Unregistered(Unnamed)),
            ]);
        }

        var text = output.ToString();
        Assert.Contains("Your other machines added 2 items since this machine last synced.", text);
        Assert.Matches(@"skill sofia-sql-style +from sofia-laptop", text);
        Assert.Matches(@"agent money-math +from unregistered machine d6921baa", text);
        Assert.Contains(MachineLabels.UnregisteredNote, text);
        Assert.Contains("Install these 2 here?", text);
    }

    private static string Render(int width, Func<int> render)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.No,
        });
        console.Profile.Width = width;
        using (FlowConsole.Capture(console))
            render();
        return output.ToString().Replace("\r", "");
    }
}
